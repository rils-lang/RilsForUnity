using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Rils.CSharp;
using RilsForUnity;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Rils.Unity.Editor
{
    [ScriptedImporter(3, "rils")]
    internal sealed class RilsScriptImporter : ScriptedImporter
    {
        private static readonly Regex ModuleDeclaration = new Regex(
            @"^\s*(?:pub(?:\s*\([^)]*\))?\s+)?mod\s+([A-Za-z_][A-Za-z0-9_]*)\s*;",
            RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);

        public override void OnImportAsset(AssetImportContext context)
        {
            string fullPath = Path.GetFullPath(context.assetPath);
            RegisterModuleDependencies(context, fullPath, new HashSet<string>(StringComparer.OrdinalIgnoreCase), isRoot: true);

            try
            {
                List<byte[]> hostManifestFragments = ReadHostManifestFragments();
                var runtime = new RilsRuntime();
                RilsHostRegistry? hosts = null;
                try
                {
                    runtime.AllowStandardLibrary();
                    if (hostManifestFragments.Count != 0)
                    {
                        hosts = new RilsHostRegistry(runtime);
                        foreach (byte[] fragment in hostManifestFragments)
                        {
                            runtime.RegisterHostManifest(fragment);
                        }
                        // Generated Unity manifests use one capability per configured
                        // assembly.  The importer previously authorized only the
                        // legacy hand-written catalog capabilities, so scripts could
                        // resolve generated symbols but failed during bytecode
                        // loading with an unauthorized-capability error.
                        UnityBindingConfiguration configuration =
                            UnityBindingConfiguration.LoadProjectConfiguration();
                        foreach (string assembly in configuration.Assemblies)
                        {
                            runtime.AllowCapability(
                                "unity.generated." +
                                UnityBindingManifestEmitter.SafeFileName(assembly).ToLowerInvariant());
                        }
                        RoslynBindingManifestSynchronizer.InstallDiscoveredProviders();
                        UnityGeneratedBindingRegistry.AllowInstalledCapabilities(hosts);
                        runtime.FreezeHostRegistry();
                    }
                    string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                    string cacheDirectory = Path.Combine(projectRoot, ".rils", "cache");
                    EnsureLocalRilsGitIgnore(projectRoot);
                    using (RilsModule module = runtime.CompileFileCached(fullPath, cacheDirectory))
                    {
                        var script = ScriptableObject.CreateInstance<RilsScriptAsset>();
                        script.name = Path.GetFileNameWithoutExtension(context.assetPath);
                        script.Initialize(
                            context.assetPath,
                            module.GetBytecode(),
                            hostManifestFragments.Count == 0
                                ? Array.Empty<byte>()
                                : runtime.GetHostManifest());
                        context.AddObjectToAsset("script", script);
                        context.SetMainObject(script);

                        IReadOnlyList<string> entryIds = module.GetTraitImplementations(
                            "RilsBehaviour",
                            fullPath);
                        if (entryIds.Count == 0)
                        {
                            string relativeOsPath = context.assetPath.Replace('/', Path.DirectorySeparatorChar);
                            entryIds = module.GetTraitImplementations("RilsBehaviour", relativeOsPath);
                        }
                        if (entryIds.Count == 0)
                        {
                            entryIds = module.GetTraitImplementations("RilsBehaviour", context.assetPath);
                        }

                        foreach (string entryId in entryIds)
                        {
                            var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
                            entry.name = GetEntryDisplayName(entryId);
                            entry.Initialize(script, entryId, RilsLifecycleFlags.All);
                            context.AddObjectToAsset("entry:" + entryId, entry);
                        }
                    }
                }
                finally
                {
                    runtime.Dispose();
                    hosts?.Dispose();
                }
            }
            catch (Exception exception)
            {
                context.LogImportError(
                    $"Failed to compile Rils script '{context.assetPath}': {exception}");
            }
        }

        private static void EnsureLocalRilsGitIgnore(string projectRoot)
        {
            string rilsDirectory = Path.Combine(projectRoot, ".rils");
            string gitIgnorePath = Path.Combine(rilsDirectory, ".gitignore");
            if (File.Exists(gitIgnorePath))
            {
                return;
            }
            Directory.CreateDirectory(rilsDirectory);
            File.WriteAllText(
                gitIgnorePath,
                "# Local RilsForUnity generated state (host manifests, incremental compile cache, diagnostic reports).\n" +
                "/cache/\n" +
                "/generated/\n" +
                "/manifest/\n",
                new UTF8Encoding(false));
        }

        private static string GetEntryDisplayName(string entryId)
        {
            int separatorIndex = entryId.LastIndexOf("::", StringComparison.Ordinal);
            return separatorIndex >= 0 && separatorIndex + 2 < entryId.Length
                ? entryId.Substring(separatorIndex + 2)
                : entryId;
        }

        private static List<byte[]> ReadHostManifestFragments()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string manifestDirectory = Path.Combine(projectRoot, ".rils", "manifest");
            if (!Directory.Exists(manifestDirectory))
            {
                return new List<byte[]>();
            }
            return Directory.GetFiles(manifestDirectory, "*.rilshm", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(File.ReadAllBytes)
                .ToList();
        }

        private static void RegisterModuleDependencies(
            AssetImportContext context,
            string sourcePath,
            HashSet<string> visited,
            bool isRoot)
        {
            sourcePath = Path.GetFullPath(sourcePath);
            if (!visited.Add(sourcePath) || !File.Exists(sourcePath))
            {
                return;
            }

            string source = File.ReadAllText(sourcePath, Encoding.UTF8);
            string directory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string fileName = Path.GetFileName(sourcePath);
            bool usesSiblingDirectory = isRoot || string.Equals(fileName, "mod.rils", StringComparison.OrdinalIgnoreCase);
            string searchDirectory = usesSiblingDirectory
                ? directory
                : Path.Combine(directory, Path.GetFileNameWithoutExtension(sourcePath));

            foreach (Match match in ModuleDeclaration.Matches(source))
            {
                string moduleName = match.Groups[1].Value;
                string siblingPath = Path.Combine(searchDirectory, moduleName + ".rils");
                string nestedPath = Path.Combine(searchDirectory, moduleName, "mod.rils");
                string dependencyPath = File.Exists(siblingPath) ? siblingPath : nestedPath;
                if (!File.Exists(dependencyPath))
                {
                    continue;
                }

                string assetPath = ToAssetPath(dependencyPath);
                if (!string.IsNullOrEmpty(assetPath))
                {
                    context.DependsOnSourceAsset(assetPath);
                }
                RegisterModuleDependencies(context, dependencyPath, visited, isRoot: false);
            }
        }

        private static string ToAssetPath(string fullPath)
        {
            string projectPath = Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                .Replace('\\', '/');
            string normalizedPath = Path.GetFullPath(fullPath).Replace('\\', '/');
            string prefix = projectPath.EndsWith("/", StringComparison.Ordinal)
                ? projectPath
                : projectPath + "/";
            return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? normalizedPath.Substring(prefix.Length)
                : string.Empty;
        }
    }
}
