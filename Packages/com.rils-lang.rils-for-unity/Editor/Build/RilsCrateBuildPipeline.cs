#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

    /// Incremental per-crate build pipeline for RilsForUnity.
    /// Short-circuits unchanged crates in ~1 ms via an input-file + manifest fingerprint
    /// (zero native compiler / prune / disk write work on warm hits) and compiles only
    /// dirty entry crates into `Library/RilsBuild/` (Editor) or `StreamingAssets/RilsBuild/` (Player).
    [InitializeOnLoad]
    internal static class RilsCrateBuildPipeline
    {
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
                        manifestSignature);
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

                dirtyJobs.Add(new PendingCompileJob(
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
                var requests = new RilsBatchCompileRequest[dirtyJobs.Count];
                for (int i = 0; i < dirtyJobs.Count; i++)
                {
                    requests[i] = new RilsBatchCompileRequest(
                        dirtyJobs[i].EntryFullPath,
                        dirtyJobs[i].ArtifactKey,
                        dirtyJobs[i].PruneMode,
                        stripSymbols,
                        genericPolicy,
                        dirtyJobs[i].IsDynamicCrate);
                }

                RilsBatchCompileResult[] results = RilsEditorCompilerSession.CompileBatch(requests);
                for (int i = 0; i < dirtyJobs.Count; i++)
                {
                    PendingCompileJob job = dirtyJobs[i];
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

        private static string ComputeInputFingerprint(
            string projectRoot,
            string entryFullPath,
            string? manifestAssetPath,
            RilsBytecodePruneSetting pruneMode,
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased,
            bool isDynamicCrate = false,
            string? precomputedManifestSignature = null)
        {
            var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(manifestAssetPath))
            {
                string manifestFullPath = ResolveAssetPathToFullPath(projectRoot, manifestAssetPath!);
                var visitedCrates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectCrateInputFiles(manifestFullPath, visitedCrates, files);
            }
            else
            {
                if (File.Exists(entryFullPath)) files.Add(entryFullPath);
                string? dir = Path.GetDirectoryName(entryFullPath);
                while (!string.IsNullOrEmpty(dir))
                {
                    string candidate = Path.Combine(dir, RilsProjectManifest.FileName);
                    if (File.Exists(candidate))
                    {
                        var visitedCrates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        CollectCrateInputFiles(candidate, visitedCrates, files);
                        break;
                    }
                    if (string.Equals(Path.GetFullPath(dir), projectRoot, StringComparison.OrdinalIgnoreCase)) break;
                    dir = Path.GetDirectoryName(dir);
                }
            }

            var sb = new StringBuilder(files.Count * 64 + 128);
            sb.Append("v7|dyn=").Append(isDynamicCrate ? '1' : '0')
                .Append("|prune=").Append((int)pruneMode)
                .Append("|gp=").Append((int)genericPolicy)
                .Append("|inline=").Append(RilsProjectSettings.instance.DebugDisableInlining ? '0' : '1')
                .Append('|');
            sb.Append(precomputedManifestSignature ?? RilsEditorCompilerSession.GetCurrentManifestSignature()).Append('\n');
            foreach (string file in files)
            {
                var info = new FileInfo(file);
                sb.Append(file)
                    .Append('|')
                    .Append(info.Length)
                    .Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks)
                    .Append('\n');
            }
            return sb.ToString();
        }

        private static void CollectCrateInputFiles(
            string manifestFullPath,
            HashSet<string> visitedCrates,
            SortedSet<string> files)
        {
            manifestFullPath = Path.GetFullPath(manifestFullPath);
            if (!visitedCrates.Add(manifestFullPath) || !File.Exists(manifestFullPath))
            {
                return;
            }
            files.Add(manifestFullPath);

            string crateDir = Path.GetDirectoryName(manifestFullPath) ?? string.Empty;
            string folderName = Path.GetFileName(crateDir);
            RilsProjectManifest manifest = RilsProjectManifest.Parse(File.ReadAllText(manifestFullPath), folderName);

            foreach (string relativeSourceDir in manifest.SourceDirectories)
            {
                string sourceRoot = Path.GetFullPath(Path.Combine(crateDir, relativeSourceDir));
                if (!Directory.Exists(sourceRoot)) continue;
                CollectRilsFilesUnder(sourceRoot, crateDir, files);
            }

            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Path)) continue;
                string depManifest = Path.GetFullPath(
                    Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                CollectCrateInputFiles(depManifest, visitedCrates, files);
            }
        }

        private static void CollectRilsFilesUnder(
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
