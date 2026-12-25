#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Rils.CSharp;
using RilsForUnity;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Long-lived Editor compiler session that keeps one `RilsRuntime` and its native Tier 2
    /// in-memory `IncrementalCompiler` (module AST/type cache + per-function MIR cache) alive
    /// across edits, rebuilding only when `.rilshm` host manifests change or the AppDomain reloads.
    [InitializeOnLoad]
    internal static class RilsEditorCompilerSession
    {
        private static readonly string[] BehaviourKeepTraits = { "RilsBehaviour" };
        private static readonly object SessionLock = new object();

        private static RilsRuntime? _runtime;
        private static RilsHostRegistry? _hosts;
        private static string _manifestSignature = string.Empty;
        private static byte[] _mergedHostManifest = Array.Empty<byte>();

        static RilsEditorCompilerSession()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= DisposeSession;
            AssemblyReloadEvents.beforeAssemblyReload += DisposeSession;
            EditorApplication.quitting -= DisposeSession;
            EditorApplication.quitting += DisposeSession;
        }

        internal static string GetCurrentManifestSignature()
        {
            UnityBindingConfiguration configuration = UnityBindingConfiguration.LoadProjectConfiguration();
            List<string> manifestFiles = FindHostManifestFiles(configuration.ManifestDirectory);
            return ComputeManifestSignature(configuration.Assemblies, manifestFiles);
        }

        internal static void CompileEntry(
            string entryFullPath,
            RilsBytecodePruneSetting pruneSetting,
            out byte[] bytecode,
            out IReadOnlyList<string> behaviourEntries)
        {
            lock (SessionLock)
            {
                RilsRuntime runtime = EnsureSessionReady();
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string cacheDirectory = Path.Combine(projectRoot, ".rils", "cache");
                EnsureLocalRilsGitIgnore(projectRoot);

                using (RilsModule module = runtime.CompileFileCached(entryFullPath, cacheDirectory))
                {
                    behaviourEntries = module.GetTraitImplementations("RilsBehaviour", null);
                    if (pruneSetting == RilsBytecodePruneSetting.None)
                    {
                        bytecode = module.GetBytecode();
                    }
                    else
                    {
                        RilsPruneMode mode = pruneSetting == RilsBytecodePruneSetting.Executable
                            ? RilsPruneMode.Executable
                            : RilsPruneMode.Library;
                        using (RilsModule pruned = module.Prune(
                                   mode,
                                   keepExports: null,
                                   keepTraits: BehaviourKeepTraits))
                        {
                            bytecode = pruned.GetBytecode();
                        }
                    }
                }
            }
        }

        internal static byte[] GetMergedHostManifestBytes()
        {
            lock (SessionLock)
            {
                EnsureSessionReady();
                return _mergedHostManifest.Length == 0
                    ? Array.Empty<byte>()
                    : (byte[])_mergedHostManifest.Clone();
            }
        }

        internal static void Reset()
        {
            lock (SessionLock)
            {
                DisposeSessionLocked();
            }
        }

        private static void DisposeSession()
        {
            lock (SessionLock)
            {
                DisposeSessionLocked();
            }
        }

        private static void DisposeSessionLocked()
        {
            // Strict disposal order: RilsRuntime must be disposed before RilsHostRegistry.
            _runtime?.Dispose();
            _runtime = null;
            _hosts?.Dispose();
            _hosts = null;
            _manifestSignature = string.Empty;
            _mergedHostManifest = Array.Empty<byte>();
        }

        private static RilsRuntime EnsureSessionReady()
        {
            UnityBindingConfiguration configuration = UnityBindingConfiguration.LoadProjectConfiguration();
            List<string> manifestFiles = FindHostManifestFiles(configuration.ManifestDirectory);
            string signature = ComputeManifestSignature(configuration.Assemblies, manifestFiles);

            if (_runtime != null && string.Equals(_manifestSignature, signature, StringComparison.Ordinal))
            {
                return _runtime;
            }

            DisposeSessionLocked();

            var runtime = new RilsRuntime();
            RilsHostRegistry? hosts = null;
            try
            {
                runtime.AllowStandardLibrary();
                if (manifestFiles.Count != 0)
                {
                    hosts = new RilsHostRegistry(runtime);
                    foreach (string manifestPath in manifestFiles)
                    {
                        runtime.RegisterHostManifest(File.ReadAllBytes(manifestPath));
                    }
                    foreach (string assembly in configuration.Assemblies)
                    {
                        runtime.AllowCapability(
                            "unity.generated." +
                            UnityBindingManifestEmitter.SafeFileName(assembly).ToLowerInvariant());
                    }
                    RoslynBindingManifestSynchronizer.InstallDiscoveredProviders();
                    UnityGeneratedBindingRegistry.AllowInstalledCapabilities(hosts);
                    runtime.FreezeHostRegistry();
                    _mergedHostManifest = runtime.GetHostManifest();
                }
                else
                {
                    _mergedHostManifest = Array.Empty<byte>();
                }

                _runtime = runtime;
                _hosts = hosts;
                _manifestSignature = signature;
                return _runtime;
            }
            catch
            {
                runtime.Dispose();
                hosts?.Dispose();
                _mergedHostManifest = Array.Empty<byte>();
                throw;
            }
        }

        private static List<string> FindHostManifestFiles(string relativeManifestDir)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string manifestDirectory = Path.GetFullPath(Path.Combine(projectRoot, relativeManifestDir));
            if (!Directory.Exists(manifestDirectory))
            {
                return new List<string>();
            }
            return Directory.GetFiles(manifestDirectory, "*.rilshm", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string ComputeManifestSignature(
            IReadOnlyList<string> assemblies,
            IReadOnlyList<string> manifestFiles)
        {
            var sb = new StringBuilder(256);
            foreach (string assembly in assemblies)
            {
                sb.Append(assembly).Append('|');
            }
            sb.Append('#');
            foreach (string path in manifestFiles)
            {
                var info = new FileInfo(path);
                sb.Append(path)
                    .Append(':')
                    .Append(info.Length)
                    .Append(':')
                    .Append(info.LastWriteTimeUtc.Ticks)
                    .Append(';');
            }
            return sb.ToString();
        }

        private static void EnsureLocalRilsGitIgnore(string projectRoot)
        {
            string rilsDirectory = Path.Combine(projectRoot, ".rils");
            string gitIgnorePath = Path.Combine(rilsDirectory, ".gitignore");
            if (File.Exists(gitIgnorePath)) return;
            Directory.CreateDirectory(rilsDirectory);
            File.WriteAllText(
                gitIgnorePath,
                "# Local RilsForUnity generated state (host manifests, incremental compile cache, diagnostic reports).\n" +
                "/cache/\n" +
                "/generated/\n" +
                "/manifest/\n",
                new UTF8Encoding(false));
        }
    }
}
