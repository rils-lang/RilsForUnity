#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    internal static class UnityBindingGenerator
    {
        private const string RelativeReportPath = ".rils/generated/unity-bindings-report.json";
        private const string RelativeStatusPath = ".rils/generated/unity-bindings-status.json";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        [MenuItem("Rils/Generate Unity Bindings")]
        private static void GenerateFromMenu()
        {
            try
            {
                UnityBindingGenerationResult result = Generate(check: false);
                WriteStatus(success: true, "generated");
                AssetDatabase.Refresh();
                ReimportRilsAssets();
                Debug.Log(Summary(result));
            }
            catch (Exception exception)
            {
                WriteStatus(success: false, exception.Message);
                Debug.LogException(exception);
            }
        }

        [MenuItem("Rils/Check Generated Unity Bindings")]
        private static void CheckFromMenu()
        {
            try
            {
                UnityBindingGenerationResult result = Generate(check: true);
                WriteStatus(success: true, "current");
                Debug.Log("Unity generated bindings are current.\n" + Summary(result));
            }
            catch (Exception exception)
            {
                WriteStatus(success: false, exception.Message);
                Debug.LogException(exception);
            }
        }

        internal static UnityBindingReport GenerateReport() => Generate(check: false).Report;

        internal static UnityBindingGenerationResult Generate(bool check)
        {
            UnityBindingConfiguration configuration =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(configuration);
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string manifestRoot = ResolveOutputDirectory(
                projectRoot, configuration.ManifestDirectory, requireAssets: false);
            string unityManifestRoot = Path.Combine(manifestRoot, "unity");
            string csharpRoot = ResolveOutputDirectory(
                projectRoot, configuration.CSharpOutputDirectory, requireAssets: true);

            IReadOnlyDictionary<string, byte[]> manifests = UnityBindingManifestEmitter.Emit(scan);
            IReadOnlyDictionary<string, string> sources = UnityBindingCSharpEmitter.Emit(scan);
            var differences = new List<string>();
            SynchronizeBinary(unityManifestRoot, manifests, ".rilhm", check, differences);
            SynchronizeText(csharpRoot, sources, check, differences);
            RemoveLegacyAssemblyManifest(
                Path.Combine(manifestRoot, "UnityEngine_CoreModule.rilhm"), check, differences);
            RemoveLegacyManifestDirectory(
                Path.Combine(manifestRoot, "unity-engine"), check, differences);

            string reportPath = Path.Combine(projectRoot, RelativeReportPath);
            if (!check)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
                File.WriteAllText(reportPath, JsonUtility.ToJson(scan.Report, prettyPrint: true), Utf8);
            }
            if (differences.Count != 0 && check)
            {
                throw new InvalidOperationException(
                    "Generated Unity bindings are out of date:\n" +
                    string.Join("\n", differences.Select(path => "- " + path)));
            }
            return new UnityBindingGenerationResult(
                scan.Report,
                configuration.ManifestDirectory,
                configuration.CSharpOutputDirectory,
                manifests.Count,
                sources.Count);
        }

        private static void SynchronizeBinary(
            string root,
            IReadOnlyDictionary<string, byte[]> expected,
            string extension,
            bool check,
            List<string> differences)
        {
            Synchronize(
                root,
                expected.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                extension,
                check,
                differences);
        }

        private static void SynchronizeText(
            string root,
            IReadOnlyDictionary<string, string> expected,
            bool check,
            List<string> differences)
        {
            Synchronize(
                root,
                expected.ToDictionary(pair => pair.Key,
                    pair => Utf8.GetBytes(NormalizeLineEndings(pair.Value)),
                    StringComparer.Ordinal),
                null,
                check,
                differences);
        }

        private static string NormalizeLineEndings(string value) =>
            value.Replace("\r\n", "\n").Replace('\r', '\n');

        private static void Synchronize(
            string root,
            IReadOnlyDictionary<string, byte[]> expected,
            string? staleExtension,
            bool check,
            List<string> differences)
        {
            foreach (KeyValuePair<string, byte[]> pair in expected)
            {
                string path = Path.Combine(root, pair.Key);
                if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(pair.Value))
                {
                    differences.Add(RelativeProjectPath(path));
                    if (!check)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllBytes(path, pair.Value);
                    }
                }
            }
            if (!Directory.Exists(root)) return;
            IEnumerable<string> existing = staleExtension == null
                ? Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                    .Where(path => path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
                                   path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase))
                : Directory.EnumerateFiles(root, "*" + staleExtension, SearchOption.TopDirectoryOnly);
            foreach (string path in existing)
            {
                if (expected.ContainsKey(Path.GetFileName(path))) continue;
                differences.Add(RelativeProjectPath(path));
                if (!check)
                {
                    File.Delete(path);
                    string meta = path + ".meta";
                    if (File.Exists(meta)) File.Delete(meta);
                }
            }
        }

        private static string ResolveOutputDirectory(
            string projectRoot,
            string relative,
            bool requireAssets)
        {
            string path = Path.GetFullPath(Path.Combine(projectRoot, relative));
            string rootPrefix = projectRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Generated output '{relative}' escapes the Unity project root.");
            if (requireAssets)
            {
                string assetsPrefix = Path.Combine(projectRoot, "Assets") + Path.DirectorySeparatorChar;
                if (!path.StartsWith(assetsPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Generated C# output '{relative}' must be inside Assets.");
            }
            return path;
        }

        private static void RemoveLegacyAssemblyManifest(
            string path,
            bool check,
            List<string> differences)
        {
            if (!File.Exists(path)) return;
            differences.Add(RelativeProjectPath(path));
            if (!check) File.Delete(path);
        }

        private static void RemoveLegacyManifestDirectory(
            string path,
            bool check,
            List<string> differences)
        {
            if (!Directory.Exists(path)) return;
            differences.Add(RelativeProjectPath(path));
            if (!check) Directory.Delete(path, recursive: true);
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

        private static string RelativeProjectPath(string path)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return path.Substring(projectRoot.Length).TrimStart(Path.DirectorySeparatorChar)
                .Replace(Path.DirectorySeparatorChar, '/');
        }

        private static void WriteStatus(bool success, string message)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string path = Path.Combine(projectRoot, RelativeStatusPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonUtility.ToJson(new UnityBindingCommandStatus
            {
                success = success,
                message = message,
            }, prettyPrint: true), Utf8);
        }

        private static string Summary(UnityBindingGenerationResult result) =>
            "Unity binding generation completed\n" +
            $"Unity version: {result.Report.unityVersion}\n" +
            $"Assemblies: {result.Report.assemblies.Count}\n" +
            $"Types generated: {result.Report.generatedTypes.Count}\n" +
            $"Members generated: {result.Report.generatedMembers.Count}\n" +
            $"Mapped signature conflicts: {result.Report.conflicts.Count}\n" +
            $"Manifest fragments: {result.ManifestCount} in {result.ManifestDirectory}\n" +
            $"C# files: {result.SourceCount} in {result.CSharpOutputDirectory}\n" +
            $"Diagnostic report: {RelativeReportPath}";
    }

    internal sealed class UnityBindingGenerationResult
    {
        internal UnityBindingGenerationResult(
            UnityBindingReport report,
            string manifestDirectory,
            string csharpOutputDirectory,
            int manifestCount,
            int sourceCount)
        {
            Report = report;
            ManifestDirectory = manifestDirectory;
            CSharpOutputDirectory = csharpOutputDirectory;
            ManifestCount = manifestCount;
            SourceCount = sourceCount;
        }

        internal UnityBindingReport Report { get; }
        internal string ManifestDirectory { get; }
        internal string CSharpOutputDirectory { get; }
        internal int ManifestCount { get; }
        internal int SourceCount { get; }
    }

    [Serializable]
    internal sealed class UnityBindingCommandStatus
    {
        public bool success;
        public string message = string.Empty;
    }
}
