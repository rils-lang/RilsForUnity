#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Rils.CSharp;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Rils.Unity.Editor
{
    internal readonly struct RilsCrateBuildRecord
    {
        internal readonly string ArtifactKey;
        internal readonly bool Succeeded;
        internal readonly int BytecodeLength;
        internal readonly long ElapsedMilliseconds;
        internal readonly bool CacheHit;
        internal readonly bool DiskWritten;
        internal readonly string ErrorMessage;
        internal readonly string ErrorSourcePath;
        internal readonly int ErrorLine;
        internal readonly int ErrorColumn;

        internal RilsCrateBuildRecord(
            string artifactKey,
            bool succeeded,
            int bytecodeLength,
            long elapsedMilliseconds,
            bool cacheHit,
            bool diskWritten,
            string errorMessage,
            string errorSourcePath = "",
            int errorLine = 0,
            int errorColumn = 0)
        {
            ArtifactKey = artifactKey;
            Succeeded = succeeded;
            BytecodeLength = bytecodeLength;
            ElapsedMilliseconds = elapsedMilliseconds;
            CacheHit = cacheHit;
            DiskWritten = diskWritten;
            ErrorMessage = errorMessage;
            ErrorSourcePath = errorSourcePath ?? string.Empty;
            ErrorLine = errorLine;
            ErrorColumn = errorColumn;
        }
    }

    internal readonly struct RilsBuildAllSummary
    {
        internal readonly int EntryCrateCount;
        internal readonly int CacheHitCount;
        internal readonly int PureLibraryCrateCount;
        internal readonly int StandaloneScriptCount;
        internal readonly int FailedCount;
        internal readonly long TotalBytecodeBytes;
        internal readonly long ElapsedMilliseconds;
        internal readonly RilsHostUsageReport AggregatedUsage;

        internal RilsBuildAllSummary(
            int entryCrateCount,
            int cacheHitCount,
            int pureLibraryCrateCount,
            int standaloneScriptCount,
            int failedCount,
            long totalBytecodeBytes,
            long elapsedMilliseconds,
            RilsHostUsageReport? aggregatedUsage = null)
        {
            EntryCrateCount = entryCrateCount;
            CacheHitCount = cacheHitCount;
            PureLibraryCrateCount = pureLibraryCrateCount;
            StandaloneScriptCount = standaloneScriptCount;
            FailedCount = failedCount;
            TotalBytecodeBytes = totalBytecodeBytes;
            ElapsedMilliseconds = elapsedMilliseconds;
            AggregatedUsage = aggregatedUsage ?? new RilsHostUsageReport();
        }
    }

    internal readonly struct RilsCrateDependencyNode
    {
        internal readonly string Id;
        internal readonly IReadOnlyList<string> DependencyIds;

        internal RilsCrateDependencyNode(string id, IReadOnlyList<string> dependencyIds)
        {
            Id = id;
            DependencyIds = dependencyIds ?? Array.Empty<string>();
        }
    }

    /// Per-build-pass O(N) cache of parsed `rils.toml` manifests, direct dependency edges,
    /// and compact SHA-256 digests of each crate's own source files. Eliminates O(crates * files)
    /// redundant disk traversal when fingerprinting multi-crate DAGs and supplies exact dependency
    /// edges for topological layered compilation.
    internal sealed class RilsBuildPassCrateCache
    {
        internal sealed class CrateEntry
        {
            internal readonly string ManifestFullPath;
            internal readonly string OwnFilesDigest;
            internal readonly IReadOnlyList<string> DirectDependencyManifests;

            internal CrateEntry(
                string manifestFullPath,
                string ownFilesDigest,
                IReadOnlyList<string> directDependencyManifests)
            {
                ManifestFullPath = manifestFullPath;
                OwnFilesDigest = ownFilesDigest;
                DirectDependencyManifests = directDependencyManifests;
            }
        }

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly Dictionary<string, CrateEntry?> _entries =
            new Dictionary<string, CrateEntry?>(StringComparer.OrdinalIgnoreCase);

        internal int ManifestScanCount { get; private set; }

        internal IEnumerable<CrateEntry> LoadedEntries =>
            _entries.Values.Where(entry => entry != null)!;

        internal CrateEntry? GetOrLoad(string manifestFullPath)
        {
            if (string.IsNullOrWhiteSpace(manifestFullPath))
            {
                return null;
            }

            string canonical = Path.GetFullPath(manifestFullPath);
            if (_entries.TryGetValue(canonical, out CrateEntry? cached))
            {
                return cached;
            }

            if (!File.Exists(canonical))
            {
                _entries[canonical] = null;
                return null;
            }

            ManifestScanCount++;

            string crateDir = Path.GetDirectoryName(canonical) ?? string.Empty;
            string folderName = Path.GetFileName(crateDir);
            RilsProjectManifest manifest = RilsProjectManifest.Parse(File.ReadAllText(canonical), folderName);

            var ownFiles = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { canonical };
            foreach (string relativeSourceDir in manifest.SourceDirectories)
            {
                string sourceRoot = Path.GetFullPath(Path.Combine(crateDir, relativeSourceDir));
                if (!Directory.Exists(sourceRoot)) continue;
                RilsCrateBuildPipeline.CollectRilsFilesUnder(sourceRoot, crateDir, ownFiles);
            }

            var digestInput = new StringBuilder(ownFiles.Count * 72);
            foreach (string file in ownFiles)
            {
                var info = new FileInfo(file);
                digestInput.Append(file)
                    .Append('|')
                    .Append(info.Length)
                    .Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks)
                    .Append('\n');
            }
            string ownDigest = ComputeSha256Hex(digestInput.ToString());

            var deps = new List<string>();
            var seenDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Path)) continue;
                string depManifest = Path.GetFullPath(
                    Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                if (seenDeps.Add(depManifest) && File.Exists(depManifest))
                {
                    deps.Add(depManifest);
                }
            }

            var entry = new CrateEntry(canonical, ownDigest, deps);
            _entries[canonical] = entry;
            return entry;
        }

        internal List<CrateEntry> CollectTransitiveCratesSorted(string manifestFullPath)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var collected = new List<CrateEntry>();

            void Visit(string path)
            {
                string canonical = Path.GetFullPath(path);
                if (!visited.Add(canonical)) return;
                CrateEntry? entry = GetOrLoad(canonical);
                if (entry == null) return;
                collected.Add(entry);
                for (int i = 0; i < entry.DirectDependencyManifests.Count; i++)
                {
                    Visit(entry.DirectDependencyManifests[i]);
                }
            }

            Visit(manifestFullPath);
            collected.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ManifestFullPath, b.ManifestFullPath));
            return collected;
        }

        internal static string ComputeSha256Hex(string text)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Utf8.GetBytes(text));
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }
    }

    /// Incremental per-crate build pipeline for RilsForUnity.
    /// Short-circuits unchanged crates in ~1 ms via an O(N) cached input-file + manifest fingerprint
    /// (zero native compiler / prune / disk write work on warm hits) and compiles only dirty crates
    /// in topological dependency layers into `Library/RilsBuild/` (Editor) or `StreamingAssets/RilsBuild/` (Player).
    [InitializeOnLoad]
    internal static class RilsCrateBuildPipeline
    {
        // When a build pass compiles more than this many dirty crates (e.g. cold full build or
        // large multi-crate rebuild), recycle worker runtimes per job to keep Unity Editor RSS
        // bounded and return idle RAM to baseline once the bulk build completes.
        internal const int BulkRecycleDirtyCrateThreshold = 4;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly Dictionary<string, RilsCrateBuildRecord> BuildRecords =
            new Dictionary<string, RilsCrateBuildRecord>(StringComparer.OrdinalIgnoreCase);

        static RilsCrateBuildPipeline()
        {
            RilsProjectSettings.instance.ApplyDebuggerSettingsToRuntime();
            RilsUnityRuntime.ResolveEditorBytecode = ResolveEditorBytecode;
            RilsUnityRuntime.ResolveEditorBytecodeByArtifactKey = ResolveEditorBytecodeByArtifactKey;
            RilsUnityRuntime.ResolveEditorHostManifest = ResolveEditorHostManifest;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        internal static string EditorBuildOutputRoot
        {
            get
            {
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.Combine(projectRoot, "Library", StreamingAssetsRilsArtifactProvider.BuildFolderName);
            }
        }

        internal static bool TryGetBuildRecord(string artifactKey, out RilsCrateBuildRecord record)
        {
            if (BuildRecords.TryGetValue(artifactKey, out record))
            {
                return true;
            }
            if (RilsCompileErrorStore.TryGetErrorByArtifactKey(artifactKey, out RilsCompileErrorEntry persistedError))
            {
                record = persistedError.ToBuildRecord();
                return true;
            }
            record = default;
            return false;
        }

        internal static string GetEditorArtifactFullPath(string artifactKey) =>
            Path.Combine(EditorBuildOutputRoot, artifactKey.Replace('/', Path.DirectorySeparatorChar));

        internal static RilsCrateBuildRecord BuildProjectCrate(
            RilsProjectAsset project,
            RilsBytecodePruneSetting pruneMode,
            string? outputRoot = null)
        {
            if (project == null) throw new ArgumentNullException(nameof(project));
            string artifactKey = !string.IsNullOrWhiteSpace(project.ArtifactKey)
                ? project.ArtifactKey
                : RilsBehaviourSourceScanner.ComputeCrateArtifactKey(project.ProjectName);
            if (string.IsNullOrWhiteSpace(project.EntrySourcePath))
            {
                return new RilsCrateBuildRecord(
                    artifactKey,
                    succeeded: true,
                    bytecodeLength: 0,
                    elapsedMilliseconds: 0,
                    cacheHit: true,
                    diskWritten: false,
                    errorMessage: string.Empty);
            }

            return BuildSourceArtifact(
                project.EntrySourcePath,
                project.ManifestAssetPath,
                artifactKey,
                pruneMode,
                outputRoot ?? EditorBuildOutputRoot,
                useFingerprintCache: outputRoot == null,
                isDynamicCrate: true);
        }

        internal static RilsCrateBuildRecord BuildStandaloneScript(
            RilsScriptAsset script,
            RilsBytecodePruneSetting pruneMode,
            string? outputRoot = null)
        {
            if (script == null) throw new ArgumentNullException(nameof(script));
            if (script.IsCrateOwned || !script.HasEntries || string.IsNullOrWhiteSpace(script.SourceName))
            {
                return new RilsCrateBuildRecord(
                    script.ArtifactKey,
                    succeeded: true,
                    bytecodeLength: 0,
                    elapsedMilliseconds: 0,
                    cacheHit: true,
                    diskWritten: false,
                    errorMessage: string.Empty);
            }

            return BuildSourceArtifact(
                script.SourceName,
                manifestAssetPath: null,
                script.ArtifactKey,
                pruneMode,
                outputRoot ?? EditorBuildOutputRoot,
                useFingerprintCache: outputRoot == null,
                isDynamicCrate: false);
        }

        private readonly struct PendingCompileJob
        {
            internal readonly string NodeId;
            internal readonly string ManifestFullPath;
            internal readonly string EntryAssetPath;
            internal readonly string ImporterAssetPath;
            internal readonly string DisplayName;
            internal readonly string EntryFullPath;
            internal readonly string ArtifactKey;
            internal readonly string OutputPath;
            internal readonly string FingerprintPath;
            internal readonly string? Fingerprint;
            internal readonly bool UseFingerprintCache;
            internal readonly RilsBytecodePruneSetting PruneMode;
            internal readonly bool IsDynamicCrate;

            internal PendingCompileJob(
                string nodeId,
                string manifestFullPath,
                string entryAssetPath,
                string importerAssetPath,
                string displayName,
                string entryFullPath,
                string artifactKey,
                string outputPath,
                string fingerprintPath,
                string? fingerprint,
                bool useFingerprintCache,
                RilsBytecodePruneSetting pruneMode,
                bool isDynamicCrate)
            {
                NodeId = nodeId;
                ManifestFullPath = manifestFullPath;
                EntryAssetPath = entryAssetPath;
                ImporterAssetPath = importerAssetPath;
                DisplayName = displayName;
                EntryFullPath = entryFullPath;
                ArtifactKey = artifactKey;
                OutputPath = outputPath;
                FingerprintPath = fingerprintPath;
                Fingerprint = fingerprint;
                UseFingerprintCache = useFingerprintCache;
                PruneMode = pruneMode;
                IsDynamicCrate = isDynamicCrate;
            }
        }

        /// Partitions dependency graph nodes into topological layers (Layer 0 = no in-set
        /// dependencies; Layer k = depends only on layers &lt; k). Nodes within each layer are
        /// ordered deterministically. If a cycle exists, remaining cyclic nodes are appended
        /// as a final deterministic fallback layer so the compiler still runs and reports the cycle.
        internal static List<List<string>> ComputeTopologicalLayers(
            IReadOnlyList<RilsCrateDependencyNode> nodes)
        {
            var layers = new List<List<string>>();
            if (nodes == null || nodes.Count == 0)
            {
                return layers;
            }

            var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var canonicalIds = new List<string>(nodes.Count);

            for (int i = 0; i < nodes.Count; i++)
            {
                string id = nodes[i].Id;
                if (string.IsNullOrEmpty(id) || inDegree.ContainsKey(id)) continue;
                inDegree[id] = 0;
                dependents[id] = new List<string>();
                canonicalIds.Add(id);
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                string id = nodes[i].Id;
                if (!inDegree.ContainsKey(id)) continue;
                var seenDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<string> deps = nodes[i].DependencyIds;
                for (int j = 0; j < deps.Count; j++)
                {
                    string dep = deps[j];
                    if (string.IsNullOrEmpty(dep)
                        || string.Equals(dep, id, StringComparison.OrdinalIgnoreCase)
                        || !inDegree.ContainsKey(dep)
                        || !seenDeps.Add(dep))
                    {
                        continue;
                    }
                    inDegree[id]++;
                    dependents[dep].Add(id);
                }
            }

            var currentLayer = new List<string>();
            for (int i = 0; i < canonicalIds.Count; i++)
            {
                if (inDegree[canonicalIds[i]] == 0)
                {
                    currentLayer.Add(canonicalIds[i]);
                }
            }
            currentLayer.Sort(StringComparer.OrdinalIgnoreCase);

            int placedCount = 0;
            while (currentLayer.Count > 0)
            {
                layers.Add(currentLayer);
                placedCount += currentLayer.Count;
                var nextLayer = new List<string>();
                for (int i = 0; i < currentLayer.Count; i++)
                {
                    List<string> children = dependents[currentLayer[i]];
                    for (int j = 0; j < children.Count; j++)
                    {
                        string child = children[j];
                        int remaining = inDegree[child] - 1;
                        inDegree[child] = remaining;
                        if (remaining == 0)
                        {
                            nextLayer.Add(child);
                        }
                    }
                }
                nextLayer.Sort(StringComparer.OrdinalIgnoreCase);
                currentLayer = nextLayer;
            }

            if (placedCount < canonicalIds.Count)
            {
                var cyclicFallback = new List<string>();
                for (int i = 0; i < canonicalIds.Count; i++)
                {
                    if (inDegree[canonicalIds[i]] > 0)
                    {
                        cyclicFallback.Add(canonicalIds[i]);
                    }
                }
                cyclicFallback.Sort(StringComparer.OrdinalIgnoreCase);
                layers.Add(cyclicFallback);
            }

            return layers;
        }

        internal static RilsBuildAllSummary BuildAllEntryArtifacts(
            RilsBytecodePruneSetting pruneMode,
            bool logSummary,
            string? outputRoot = null,
            bool stripSymbols = false,
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased)
        {
            string targetRoot = outputRoot ?? EditorBuildOutputRoot;
            bool useFingerprintCache = outputRoot == null;
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string manifestSignature = useFingerprintCache
                ? RilsEditorCompilerSession.GetCurrentManifestSignature()
                : string.Empty;
            var crateCache = new RilsBuildPassCrateCache();
            var stopwatch = Stopwatch.StartNew();

            int entryCrates = 0;
            int cacheHits = 0;
            int pureLibraries = 0;
            int standaloneScripts = 0;
            int failed = 0;
            long totalBytes = 0;

            var artifactOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dirtyJobs = new List<PendingCompileJob>();
            var collectedUsageReports = new List<RilsHostUsageReport>();

            void QueueOrHit(string entryAssetPath, string? manifestAssetPath, string displayName, string artifactKey, bool isDynamicCrate)
            {
                string importerAssetPath = !string.IsNullOrWhiteSpace(manifestAssetPath)
                    ? manifestAssetPath!
                    : entryAssetPath;
                string entryFullPath = ResolveAssetPathToFullPath(projectRoot, entryAssetPath);
                string manifestFullPath = !string.IsNullOrWhiteSpace(manifestAssetPath)
                    ? Path.GetFullPath(ResolveAssetPathToFullPath(projectRoot, manifestAssetPath!))
                    : string.Empty;
                string nodeId = !string.IsNullOrEmpty(manifestFullPath)
                    ? manifestFullPath
                    : "script:" + artifactKey;
                string outputPath = Path.Combine(targetRoot, artifactKey.Replace('/', Path.DirectorySeparatorChar));
                string fingerprintPath = outputPath + ".fp";
                string usageSidecarPath = RilsHostUsageStore.GetSidecarPath(outputPath);
                string? fingerprint = null;

                if (useFingerprintCache)
                {
                    var fpWatch = Stopwatch.StartNew();
                    fingerprint = ComputeInputFingerprint(
                        projectRoot,
                        entryFullPath,
                        manifestAssetPath,
                        pruneMode,
                        genericPolicy,
                        isDynamicCrate,
                        manifestSignature,
                        crateCache);
                    if (File.Exists(outputPath)
                        && File.Exists(fingerprintPath)
                        && File.Exists(usageSidecarPath)
                        && string.Equals(File.ReadAllText(fingerprintPath, Utf8), fingerprint, StringComparison.Ordinal))
                    {
                        int existingLength = (int)new FileInfo(outputPath).Length;
                        RilsHostUsageReport? cachedUsage = RilsHostUsageStore.TryLoadSidecar(outputPath);
                        if (cachedUsage != null)
                        {
                            collectedUsageReports.Add(cachedUsage);
                        }
                        fpWatch.Stop();
                        var hitRecord = new RilsCrateBuildRecord(
                            artifactKey,
                            succeeded: true,
                            bytecodeLength: existingLength,
                            elapsedMilliseconds: fpWatch.ElapsedMilliseconds,
                            cacheHit: true,
                            diskWritten: false,
                            errorMessage: string.Empty);
                        BuildRecords[artifactKey] = hitRecord;
                        RilsCompileErrorStore.ClearSuccess(importerAssetPath);
                        cacheHits++;
                        totalBytes += existingLength;
                        return;
                    }
                }
                else if (!string.IsNullOrEmpty(manifestFullPath))
                {
                    // Populate dependency edges for topological scheduling even when fingerprinting is bypassed.
                    crateCache.CollectTransitiveCratesSorted(manifestFullPath);
                }

                dirtyJobs.Add(new PendingCompileJob(
                    nodeId,
                    manifestFullPath,
                    entryAssetPath,
                    importerAssetPath,
                    displayName,
                    entryFullPath,
                    artifactKey,
                    outputPath,
                    fingerprintPath,
                    fingerprint,
                    useFingerprintCache,
                    pruneMode,
                    isDynamicCrate));
            }

            if (useFingerprintCache)
            {
                RilsCompileErrorStore.PruneMissingAssets();
            }

            foreach (RilsProjectAsset project in RilsProjectAssetDrawer.FindAllCrateAssets())
            {
                string artifactKey = !string.IsNullOrWhiteSpace(project.ArtifactKey)
                    ? project.ArtifactKey
                    : RilsBehaviourSourceScanner.ComputeCrateArtifactKey(project.ProjectName);

                if (artifactOwners.TryGetValue(artifactKey, out string? existingOwner))
                {
                    Debug.LogError(
                        $"[RilsBuild] Duplicate crate artifact key '{artifactKey}' between " +
                        $"'{existingOwner}' and '{project.ManifestAssetPath}'. Rename one crate in its rils.toml.");
                    failed++;
                    continue;
                }
                artifactOwners[artifactKey] = project.ManifestAssetPath;

                if (project.HasEntries) entryCrates++;
                else pureLibraries++;

                if (!string.IsNullOrWhiteSpace(project.EntrySourcePath))
                {
                    QueueOrHit(project.EntrySourcePath, project.ManifestAssetPath, project.ProjectName, artifactKey, isDynamicCrate: true);
                }
            }

            foreach (RilsScriptAsset script in FindStandaloneEntryScripts())
            {
                standaloneScripts++;
                if (!string.IsNullOrWhiteSpace(script.SourceName))
                {
                    QueueOrHit(script.SourceName, manifestAssetPath: null, Path.GetFileNameWithoutExtension(script.SourceName), script.ArtifactKey, isDynamicCrate: false);
                }
            }

            if (dirtyJobs.Count > 0)
            {
                // Order dirty crates into topological dependency layers (upstream dependencies first)
                // so every upstream `.rilsmeta` artifact is persisted to `.rils/cache/` before any
                // downstream layer starts compiling in parallel.
                var graphNodes = new List<RilsCrateDependencyNode>();
                var addedNodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (RilsBuildPassCrateCache.CrateEntry entry in crateCache.LoadedEntries)
                {
                    if (addedNodeIds.Add(entry.ManifestFullPath))
                    {
                        graphNodes.Add(new RilsCrateDependencyNode(
                            entry.ManifestFullPath,
                            entry.DirectDependencyManifests));
                    }
                }

                var dirtyJobByNodeId = new Dictionary<string, PendingCompileJob>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < dirtyJobs.Count; i++)
                {
                    PendingCompileJob job = dirtyJobs[i];
                    dirtyJobByNodeId[job.NodeId] = job;
                    if (addedNodeIds.Add(job.NodeId))
                    {
                        IReadOnlyList<string> deps = !string.IsNullOrEmpty(job.ManifestFullPath)
                            ? crateCache.GetOrLoad(job.ManifestFullPath)?.DirectDependencyManifests ?? Array.Empty<string>()
                            : Array.Empty<string>();
                        graphNodes.Add(new RilsCrateDependencyNode(job.NodeId, deps));
                    }
                }

                List<List<string>> topoLayers = ComputeTopologicalLayers(graphNodes);
                bool recycleRuntimeAfterJob = dirtyJobs.Count > BulkRecycleDirtyCrateThreshold;

                for (int layerIdx = 0; layerIdx < topoLayers.Count; layerIdx++)
                {
                    List<string> layerIds = topoLayers[layerIdx];
                    var layerJobs = new List<PendingCompileJob>(layerIds.Count);
                    for (int i = 0; i < layerIds.Count; i++)
                    {
                        if (dirtyJobByNodeId.TryGetValue(layerIds[i], out PendingCompileJob job))
                        {
                            layerJobs.Add(job);
                        }
                    }

                    if (layerJobs.Count == 0)
                    {
                        continue;
                    }

                    var requests = new RilsBatchCompileRequest[layerJobs.Count];
                    for (int i = 0; i < layerJobs.Count; i++)
                    {
                        requests[i] = new RilsBatchCompileRequest(
                            layerJobs[i].EntryFullPath,
                            layerJobs[i].ArtifactKey,
                            layerJobs[i].PruneMode,
                            stripSymbols,
                            genericPolicy,
                            layerJobs[i].IsDynamicCrate,
                            collectBehaviourEntries: false,
                            recycleRuntimeAfterJob: recycleRuntimeAfterJob);
                    }

                    RilsBatchCompileResult[] results = RilsEditorCompilerSession.CompileBatch(requests);
                    for (int i = 0; i < layerJobs.Count; i++)
                    {
                        PendingCompileJob job = layerJobs[i];
                        RilsBatchCompileResult res = results[i];
                        if (!res.Succeeded)
                        {
                            Exception error = res.Error ?? new InvalidOperationException("Compilation failed");
                            string formatted = RilsSourceDiagnostics.FormatCompileError(
                                job.EntryAssetPath,
                                error,
                                out RilsSourceLocation? loc);
                            string sourcePath = loc.HasValue ? loc.Value.DisplayPath : job.EntryAssetPath;
                            int errLine = loc.HasValue ? loc.Value.Line : 0;
                            int errCol = loc.HasValue ? loc.Value.Column : 0;
                            if (job.UseFingerprintCache)
                            {
                                RilsCompileErrorStore.RecordFailure(
                                    job.ImporterAssetPath,
                                    job.ArtifactKey,
                                    job.DisplayName,
                                    formatted,
                                    error.Message,
                                    sourcePath,
                                    errLine,
                                    errCol);
                            }
                            else
                            {
                                Debug.LogError(formatted);
                            }
                            BuildRecords[job.ArtifactKey] = new RilsCrateBuildRecord(
                                job.ArtifactKey,
                                succeeded: false,
                                bytecodeLength: 0,
                                elapsedMilliseconds: res.ElapsedMilliseconds,
                                cacheHit: false,
                                diskWritten: false,
                                errorMessage: error.Message,
                                errorSourcePath: sourcePath,
                                errorLine: errLine,
                                errorColumn: errCol);
                            failed++;
                            continue;
                        }

                        bool written = WriteIfChanged(job.OutputPath, res.Bytecode);
                        if (job.UseFingerprintCache)
                        {
                            RilsHostUsageStore.SaveSidecar(job.OutputPath, res.HostUsageJson);
                            if (job.Fingerprint != null)
                            {
                                WriteTextIfChanged(job.FingerprintPath, job.Fingerprint);
                            }
                            RilsCompileErrorStore.ClearSuccess(job.ImporterAssetPath);
                        }
                        collectedUsageReports.Add(RilsHostUsageStore.ParseJson(res.HostUsageJson));
                        BuildRecords[job.ArtifactKey] = new RilsCrateBuildRecord(
                            job.ArtifactKey,
                            succeeded: true,
                            bytecodeLength: res.Bytecode.Length,
                            elapsedMilliseconds: res.ElapsedMilliseconds,
                            cacheHit: false,
                            diskWritten: written,
                            errorMessage: string.Empty);
                        totalBytes += res.Bytecode.Length;
                    }
                }
            }

            SyncSharedHostManifest(targetRoot);
            RilsHostUsageReport aggregatedUsage = RilsHostUsageStore.Merge(collectedUsageReports);

            stopwatch.Stop();
            var summary = new RilsBuildAllSummary(
                entryCrates,
                cacheHits,
                pureLibraries,
                standaloneScripts,
                failed,
                totalBytes,
                stopwatch.ElapsedMilliseconds,
                aggregatedUsage);

            if (logSummary)
            {
                Debug.Log(
                    $"[RilsBuild] Built {entryCrates} behaviour crate(s) + {pureLibraries} library crate(s) + {standaloneScripts} standalone script(s) " +
                    $"({cacheHits} cache hit(s)) in {summary.ElapsedMilliseconds} ms | " +
                    $"Total={totalBytes:N0} B (prune={pruneMode}) | Failed={failed}");
            }

            return summary;
        }

        internal static void ClearBuildCache()
        {
            RilsEditorCompilerSession.Reset();
            BuildRecords.Clear();
            RilsCompileErrorStore.ClearAll();

            string editorBuildRoot = EditorBuildOutputRoot;
            if (Directory.Exists(editorBuildRoot))
            {
                Directory.Delete(editorBuildRoot, recursive: true);
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string diskCacheDir = Path.Combine(projectRoot, ".rils", "cache");
            if (Directory.Exists(diskCacheDir))
            {
                Directory.Delete(diskCacheDir, recursive: true);
            }
            Debug.Log("[RilsBuild] Cleared Library/RilsBuild/, .rils/cache/, and in-memory incremental compiler session.");
        }

        private static string ResolveAssetPathToFullPath(string projectRoot, string assetPath)
        {
            string resolved = RilsProjectManifest.ResolveAssetFullPath(assetPath);
            if (!string.IsNullOrEmpty(resolved))
            {
                return resolved;
            }
            return Path.GetFullPath(Path.Combine(projectRoot, assetPath));
        }

        private static RilsCrateBuildRecord BuildSourceArtifact(
            string entryAssetPath,
            string? manifestAssetPath,
            string artifactKey,
            RilsBytecodePruneSetting pruneMode,
            string targetRoot,
            bool useFingerprintCache,
            bool isDynamicCrate)
        {
            string importerAssetPath = !string.IsNullOrWhiteSpace(manifestAssetPath)
                ? manifestAssetPath!
                : entryAssetPath;
            string displayName = !string.IsNullOrWhiteSpace(manifestAssetPath)
                ? Path.GetFileName(Path.GetDirectoryName(manifestAssetPath) ?? artifactKey)
                : Path.GetFileNameWithoutExtension(entryAssetPath);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string entryFullPath = ResolveAssetPathToFullPath(projectRoot, entryAssetPath);
                string outputPath = Path.Combine(targetRoot, artifactKey.Replace('/', Path.DirectorySeparatorChar));
                string fingerprintPath = outputPath + ".fp";
                string usageSidecarPath = RilsHostUsageStore.GetSidecarPath(outputPath);
                string? fingerprint = null;

                if (useFingerprintCache)
                {
                    fingerprint = ComputeInputFingerprint(
                        projectRoot,
                        entryFullPath,
                        manifestAssetPath,
                        pruneMode,
                        RilsGenericPolicy.PreferTypeErased,
                        isDynamicCrate);

                    // Fast short-circuit: when all transitive crate inputs + host manifests + prune mode
                    // match the last build and the output `.rilsbc` + `.usage.json` exist on disk, skip
                    // native compilation and pruning completely (~1 ms).
                    if (File.Exists(outputPath)
                        && File.Exists(fingerprintPath)
                        && File.Exists(usageSidecarPath)
                        && string.Equals(File.ReadAllText(fingerprintPath, Utf8), fingerprint, StringComparison.Ordinal))
                    {
                        int existingLength = (int)new FileInfo(outputPath).Length;
                        stopwatch.Stop();
                        var hitRecord = new RilsCrateBuildRecord(
                            artifactKey,
                            succeeded: true,
                            bytecodeLength: existingLength,
                            elapsedMilliseconds: stopwatch.ElapsedMilliseconds,
                            cacheHit: true,
                            diskWritten: false,
                            errorMessage: string.Empty);
                        BuildRecords[artifactKey] = hitRecord;
                        RilsCompileErrorStore.ClearSuccess(importerAssetPath);
                        return hitRecord;
                    }
                }

                RilsEditorCompilerSession.CompileEntry(
                    entryFullPath,
                    pruneMode,
                    out byte[] bytecode,
                    out _,
                    out string hostUsageJson,
                    shardKey: artifactKey,
                    isDynamicCrate: isDynamicCrate);

                bool written = WriteIfChanged(outputPath, bytecode);
                if (useFingerprintCache)
                {
                    RilsHostUsageStore.SaveSidecar(outputPath, hostUsageJson);
                    if (fingerprint != null)
                    {
                        WriteTextIfChanged(fingerprintPath, fingerprint);
                    }
                    RilsCompileErrorStore.ClearSuccess(importerAssetPath);
                }
                stopwatch.Stop();

                var record = new RilsCrateBuildRecord(
                    artifactKey,
                    succeeded: true,
                    bytecodeLength: bytecode.Length,
                    elapsedMilliseconds: stopwatch.ElapsedMilliseconds,
                    cacheHit: false,
                    diskWritten: written,
                    errorMessage: string.Empty);
                BuildRecords[artifactKey] = record;
                return record;
            }
            catch (Exception exception)
            {
                stopwatch.Stop();
                string formatted = RilsSourceDiagnostics.FormatCompileError(
                    entryAssetPath,
                    exception,
                    out RilsSourceLocation? loc);
                string sourcePath = loc.HasValue ? loc.Value.DisplayPath : entryAssetPath;
                int errLine = loc.HasValue ? loc.Value.Line : 0;
                int errCol = loc.HasValue ? loc.Value.Column : 0;
                if (useFingerprintCache)
                {
                    RilsCompileErrorStore.RecordFailure(
                        importerAssetPath,
                        artifactKey,
                        displayName,
                        formatted,
                        exception.Message,
                        sourcePath,
                        errLine,
                        errCol);
                }
                else
                {
                    Debug.LogError(formatted);
                }
                var failedRecord = new RilsCrateBuildRecord(
                    artifactKey,
                    succeeded: false,
                    bytecodeLength: 0,
                    elapsedMilliseconds: stopwatch.ElapsedMilliseconds,
                    cacheHit: false,
                    diskWritten: false,
                    errorMessage: exception.Message,
                    errorSourcePath: sourcePath,
                    errorLine: errLine,
                    errorColumn: errCol);
                BuildRecords[artifactKey] = failedRecord;
                return failedRecord;
            }
        }

        internal static string ComputeInputFingerprint(
            string projectRoot,
            string entryFullPath,
            string? manifestAssetPath,
            RilsBytecodePruneSetting pruneMode,
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased,
            bool isDynamicCrate = false,
            string? precomputedManifestSignature = null,
            RilsBuildPassCrateCache? crateCache = null)
        {
            RilsBuildPassCrateCache cache = crateCache ?? new RilsBuildPassCrateCache();
            string? manifestFullPath = null;
            if (!string.IsNullOrWhiteSpace(manifestAssetPath))
            {
                manifestFullPath = ResolveAssetPathToFullPath(projectRoot, manifestAssetPath!);
            }
            else
            {
                string? dir = Path.GetDirectoryName(entryFullPath);
                while (!string.IsNullOrEmpty(dir))
                {
                    string candidate = Path.Combine(dir, RilsProjectManifest.FileName);
                    if (File.Exists(candidate))
                    {
                        manifestFullPath = candidate;
                        break;
                    }
                    if (string.Equals(Path.GetFullPath(dir), projectRoot, StringComparison.OrdinalIgnoreCase)) break;
                    dir = Path.GetDirectoryName(dir);
                }
            }

            var sb = new StringBuilder(512);
            sb.Append("v8|dyn=").Append(isDynamicCrate ? '1' : '0')
                .Append("|prune=").Append((int)pruneMode)
                .Append("|gp=").Append((int)genericPolicy)
                .Append("|inline=").Append(RilsProjectSettings.instance.DebugDisableInlining ? '0' : '1')
                .Append('|');
            sb.Append(precomputedManifestSignature ?? RilsEditorCompilerSession.GetCurrentManifestSignature()).Append('\n');

            if (!string.IsNullOrEmpty(manifestFullPath))
            {
                List<RilsBuildPassCrateCache.CrateEntry> crates =
                    cache.CollectTransitiveCratesSorted(manifestFullPath!);
                for (int i = 0; i < crates.Count; i++)
                {
                    sb.Append(crates[i].ManifestFullPath)
                        .Append('|')
                        .Append(crates[i].OwnFilesDigest)
                        .Append('\n');
                }
                if (string.IsNullOrWhiteSpace(manifestAssetPath) && File.Exists(entryFullPath))
                {
                    var info = new FileInfo(entryFullPath);
                    sb.Append(Path.GetFullPath(entryFullPath))
                        .Append('|')
                        .Append(info.Length)
                        .Append('|')
                        .Append(info.LastWriteTimeUtc.Ticks)
                        .Append('\n');
                }
            }
            else if (File.Exists(entryFullPath))
            {
                var info = new FileInfo(entryFullPath);
                sb.Append(Path.GetFullPath(entryFullPath))
                    .Append('|')
                    .Append(info.Length)
                    .Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks)
                    .Append('\n');
            }

            return sb.ToString();
        }

        internal static void CollectRilsFilesUnder(
            string directory,
            string owningCrateDir,
            SortedSet<string> files)
        {
            foreach (string file in Directory.GetFiles(directory, "*.rils", SearchOption.TopDirectoryOnly))
            {
                files.Add(Path.GetFullPath(file));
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
                CollectRilsFilesUnder(subDir, owningCrateDir, files);
            }
        }

        private static byte[]? ResolveEditorBytecode(RilsEntryAsset entry)
        {
            if (entry == null)
            {
                return null;
            }
            string artifactKey = !string.IsNullOrWhiteSpace(entry.ArtifactKey)
                ? entry.ArtifactKey
                : entry.IsProjectBacked && entry.Project != null
                    ? RilsBehaviourSourceScanner.ComputeCrateArtifactKey(entry.Project.ProjectName)
                    : string.Empty;
            if (string.IsNullOrWhiteSpace(artifactKey))
            {
                return null;
            }

            string artifactPath = GetEditorArtifactFullPath(artifactKey);
            if (EditorApplication.isPlayingOrWillChangePlaymode
                && RilsProjectSettings.instance.BuildOnPlayMode
                && File.Exists(artifactPath))
            {
                return File.ReadAllBytes(artifactPath);
            }

            RilsBytecodePruneSetting pruneMode = RilsProjectSettings.instance.EditorPruneMode;
            RilsCrateBuildRecord record = entry.IsProjectBacked
                ? BuildProjectCrate(entry.Project!, pruneMode)
                : BuildStandaloneScript(entry.Script, pruneMode);
            if (!record.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Failed to compile Rils artifact '{artifactKey}' ({entry.SourceName}): {record.ErrorMessage}");
            }

            return File.Exists(artifactPath) ? File.ReadAllBytes(artifactPath) : null;
        }

        private static byte[]? ResolveEditorBytecodeByArtifactKey(string artifactKey)
        {
            if (string.IsNullOrWhiteSpace(artifactKey))
            {
                return null;
            }
            string artifactPath = GetEditorArtifactFullPath(artifactKey);
            if (EditorApplication.isPlayingOrWillChangePlaymode
                && RilsProjectSettings.instance.BuildOnPlayMode
                && File.Exists(artifactPath))
            {
                return File.ReadAllBytes(artifactPath);
            }

            RilsBytecodePruneSetting pruneMode = RilsProjectSettings.instance.EditorPruneMode;
            foreach (RilsProjectAsset project in RilsProjectAssetDrawer.FindAllCrateAssets())
            {
                string key = !string.IsNullOrWhiteSpace(project.ArtifactKey)
                    ? project.ArtifactKey
                    : RilsBehaviourSourceScanner.ComputeCrateArtifactKey(project.ProjectName);
                if (string.Equals(key, artifactKey, StringComparison.OrdinalIgnoreCase))
                {
                    RilsCrateBuildRecord record = BuildProjectCrate(project, pruneMode);
                    if (!record.Succeeded)
                    {
                        throw new InvalidOperationException(
                            $"Failed to compile dependency crate '{project.ProjectName}' ('{artifactKey}'): {record.ErrorMessage}");
                    }
                    return File.Exists(artifactPath) ? File.ReadAllBytes(artifactPath) : null;
                }
            }

            return File.Exists(artifactPath) ? File.ReadAllBytes(artifactPath) : null;
        }

        private static byte[]? ResolveEditorHostManifest()
        {
            byte[] bytes = RilsEditorCompilerSession.GetMergedHostManifestBytes();
            if (bytes.Length != 0)
            {
                SyncSharedHostManifest(EditorBuildOutputRoot, bytes);
            }
            return bytes;
        }

        internal static bool EvaluatePlayModeGate(out string reason)
        {
            reason = string.Empty;
            RilsProjectSettings settings = RilsProjectSettings.instance;
            int failedCount = 0;

            if (settings.BuildOnPlayMode)
            {
                RilsBuildAllSummary summary = BuildAllEntryArtifacts(
                    settings.EditorPruneMode,
                    logSummary: false);
                failedCount = summary.FailedCount;
            }

            RilsCompileErrorStore.PruneMissingAssets();
            int persistedErrors = RilsCompileErrorStore.ErrorCount;
            int totalErrors = Math.Max(failedCount, persistedErrors);

            if (settings.BlockPlayModeOnCompileErrors && totalErrors > 0)
            {
                reason =
                    $"[RilsBuild] All Rils compiler errors have to be fixed before you can enter Play Mode! " +
                    $"({totalErrors} crate/script error(s)).";
                return true;
            }
            return false;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode) return;
            if (EvaluatePlayModeGate(out string reason))
            {
                Debug.LogError(reason);
                EditorApplication.isPlaying = false;
                ShowPlayModeBlockedNotification(Math.Max(1, RilsCompileErrorStore.ErrorCount));
            }
        }

        private static void ShowPlayModeBlockedNotification(int errorCount)
        {
            if (Application.isBatchMode) return;
            var content = new GUIContent(
                $"All Rils compiler errors have to be fixed\nbefore you can enter playmode!\n({errorCount} error(s) — check Console)");

            foreach (SceneView sceneView in SceneView.sceneViews)
            {
                if (sceneView != null)
                {
                    sceneView.ShowNotification(content);
                }
            }

            foreach (EditorWindow window in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (window != null
                    && string.Equals(window.GetType().FullName, "UnityEditor.GameView", StringComparison.Ordinal))
                {
                    window.ShowNotification(content);
                }
            }
        }

        private static List<RilsScriptAsset> FindStandaloneEntryScripts()
        {
            var results = new List<RilsScriptAsset>();
            foreach (string guid in AssetDatabase.FindAssets("t:RilsScriptAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                var script = AssetDatabase.LoadAssetAtPath<RilsScriptAsset>(path);
                if (script != null && !script.IsCrateOwned && script.HasEntries)
                {
                    results.Add(script);
                }
            }
            return results
                .OrderBy(script => script.SourceName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void SyncSharedHostManifest(string targetRoot, byte[]? precomputed = null)
        {
            byte[] manifestBytes = precomputed ?? RilsEditorCompilerSession.GetMergedHostManifestBytes();
            if (manifestBytes.Length == 0) return;
            string hostPath = Path.Combine(targetRoot, StreamingAssetsRilsArtifactProvider.HostManifestFileName);
            WriteIfChanged(hostPath, manifestBytes);
        }

        private static bool WriteIfChanged(string fullPath, byte[] bytes)
        {
            if (File.Exists(fullPath))
            {
                byte[] existing = File.ReadAllBytes(fullPath);
                if (BytesEqual(existing, bytes))
                {
                    return false;
                }
            }

            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllBytes(fullPath, bytes);
            return true;
        }

        private static void WriteTextIfChanged(string fullPath, string text)
        {
            if (File.Exists(fullPath) && string.Equals(File.ReadAllText(fullPath, Utf8), text, StringComparison.Ordinal))
            {
                return;
            }
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(fullPath, text, Utf8);
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
