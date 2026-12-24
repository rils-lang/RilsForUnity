#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RilsForUnity;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    [InitializeOnLoad]
    internal static class RoslynBindingManifestSynchronizer
    {
        private const string RelativeManifestDirectory = ".rils/manifest/local";
        private static bool _scheduled;

        static RoslynBindingManifestSynchronizer()
        {
            Schedule();
        }

        [UnityEditor.Callbacks.DidReloadScripts]
        private static void OnScriptsReloaded() => Schedule();

        private static void Schedule()
        {
            if (_scheduled) return;
            _scheduled = true;
            EditorApplication.delayCall += () =>
            {
                _scheduled = false;
                SynchronizeAfterReload();
            };
        }

        private static void SynchronizeAfterReload()
        {
            try
            {
                InstallDiscoveredProviders();
                IReadOnlyList<UnityGeneratedBindingRegistry.ManifestSnapshot> snapshots =
                    UnityGeneratedBindingRegistry.GetManifestSnapshots();
                bool changed = Synchronize(snapshots);
                // A persisted fragment may be imported during startup before generated providers
                // install their capabilities. Reimport once after every relevant assembly reload;
                // unchanged manifest bytes are still left untouched on disk.
                if (snapshots.Count == 0 && !changed) return;
                ReimportRilsAssets();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        internal static void InstallDiscoveredProviders()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()
                         .OrderBy(candidate => candidate.GetName().Name, StringComparer.Ordinal))
            {
                object[] attributes;
                try
                {
                    attributes = assembly.GetCustomAttributes(
                        typeof(RilsGeneratedBindingProviderAttribute),
                        inherit: false);
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (RilsGeneratedBindingProviderAttribute attribute in attributes)
                {
                    object? instance = Activator.CreateInstance(attribute.ProviderType, nonPublic: true);
                    if (!(instance is IRilsGeneratedBindingProvider provider))
                    {
                        throw new InvalidOperationException(
                            $"Generated Rils provider '{attribute.ProviderType.FullName}' does not implement " +
                            $"{nameof(IRilsGeneratedBindingProvider)}.");
                    }
                    provider.Install();
                }
            }
        }

        internal static bool Synchronize(
            IReadOnlyList<UnityGeneratedBindingRegistry.ManifestSnapshot> snapshots)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string root = Path.Combine(projectRoot, RelativeManifestDirectory);
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;

            foreach (UnityGeneratedBindingRegistry.ManifestSnapshot snapshot in snapshots)
            {
                // Keep readable assembly identity while preventing sanitized file-name collisions.
                string suffix = Rils.CSharp.RilsHostStableId.FromCanonicalName(snapshot.Id).ToString("x16");
                string path = Path.Combine(root, SafeFileName(snapshot.Id) + "_" + suffix + ".rilshm");
                expected.Add(Path.GetFullPath(path));
                if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(snapshot.Bytes)) continue;
                Directory.CreateDirectory(root);
                string temporary = path + ".tmp";
                File.WriteAllBytes(temporary, snapshot.Bytes);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
                changed = true;
            }

            if (!Directory.Exists(root)) return changed;
            foreach (string path in Directory.GetFiles(root, "*.rilshm", SearchOption.TopDirectoryOnly))
            {
                if (expected.Contains(Path.GetFullPath(path))) continue;
                File.Delete(path);
                changed = true;
            }
            foreach (string path in Directory.GetFiles(root, "*.rilhm", SearchOption.TopDirectoryOnly))
            {
                File.Delete(path);
                changed = true;
            }
            return changed;
        }

        private static void ReimportRilsAssets()
        {
            foreach (string sourcePath in Directory.GetFiles(
                         Application.dataPath,
                         "*.rils",
                         SearchOption.AllDirectories))
            {
                string assetPath = "Assets" + sourcePath.Substring(Application.dataPath.Length)
                    .Replace(Path.DirectorySeparatorChar, '/');
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }
        }

        private static string SafeFileName(string value)
        {
            char[] characters = value.ToCharArray();
            for (int index = 0; index < characters.Length; index++)
            {
                char character = characters[index];
                if (!(char.IsLetterOrDigit(character) || character == '-' || character == '_'))
                    characters[index] = '_';
            }
            return new string(characters);
        }
    }
}
