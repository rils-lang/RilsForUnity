#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Rils.Unity.Editor
{
    /// Unity BatchMode end-to-end import + incremental build benchmark runner.
    /// Invoked explicitly by `Tools/unity_batch_benchmark.py` via:
    ///   Unity.exe -batchmode -nographics -quit -projectPath ...
    ///             -executeMethod Rils.Unity.Editor.RilsBatchModeBenchmark.RunFromCommandLine
    ///             -rilsBenchConfig <config.json> -rilsBenchOut <result.json>
    internal static class RilsBatchModeBenchmark
    {
        [Serializable]
        private sealed class BenchmarkConfig
        {
            public string tierLabel = string.Empty;
            public string stagedDir = string.Empty;
            public string assetsBenchRelDir = "Assets/_RilsBenchTmp";
            public string leafEditTargetFullPath = string.Empty;
            public string leafEdit1Source = string.Empty;
            public string leafEdit2Source = string.Empty;
            public string coreEditTargetFullPath = string.Empty;
            public string coreEditBodySource = string.Empty;
        }

        [Serializable]
        private sealed class BenchmarkResult
        {
            public string tierLabel = string.Empty;
            public bool succeeded;
            public string error = string.Empty;

            public double baselineWsMb;
            public double baselinePeakMb;

            public double coldImportMs;
            public double wsAfterImportMb;
            public double peakAfterImportMb;

            public double coldBuildMs;
            public int coldEntryCrates;
            public int coldLibCrates;
            public int coldCacheHits;
            public int coldFailed;
            public long coldTotalBytecodeBytes;
            public int activeWorkersAfterCold;
            public double wsAfterColdMb;
            public double peakAfterColdMb;

            public double warmNoopMs;
            public int warmNoopCacheHits;

            public double leaf1ReimportMs;
            public double leaf1BuildMs;
            public int leaf1CacheHits;
            public int leaf1Failed;
            public int activeWorkersAfterLeaf1;
            public double wsAfterLeaf1Mb;

            public double leaf2ReimportMs;
            public double leaf2BuildMs;
            public int leaf2CacheHits;
            public int leaf2Failed;
            public int activeWorkersAfterLeaf2;
            public double wsAfterLeaf2Mb;

            public double coreBodyReimportMs;
            public double coreBodyBuildMs;
            public int coreBodyCacheHits;
            public int coreBodyFailed;
            public int activeWorkersAfterCoreBody;
            public double wsAfterCoreBodyMb;
            public double peakAfterCoreBodyMb;

            public double wsAfterReclaimMb;
            public int activeWorkersAfterReclaim;
            public double cleanupMs;
        }

        public static void RunFromCommandLine()
        {
            string? configPath = GetArgValue("-rilsBenchConfig");
            string? outPath = GetArgValue("-rilsBenchOut");
            if (string.IsNullOrEmpty(configPath) || string.IsNullOrEmpty(outPath))
            {
                throw new InvalidOperationException(
                    "RilsBatchModeBenchmark requires -rilsBenchConfig <path> and -rilsBenchOut <path>.");
            }

            var utf8 = new UTF8Encoding(false);
            BenchmarkConfig cfg = JsonUtility.FromJson<BenchmarkConfig>(
                File.ReadAllText(configPath!, utf8));
            var res = new BenchmarkResult { tierLabel = cfg.tierLabel };

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string assetsBenchRel = string.IsNullOrEmpty(cfg.assetsBenchRelDir)
                ? "Assets/_RilsBenchTmp"
                : cfg.assetsBenchRelDir.Replace('\\', '/').TrimEnd('/');
            string assetsBenchFull = Path.GetFullPath(Path.Combine(projectRoot, assetsBenchRel));
            Process proc = Process.GetCurrentProcess();

            void SampleMem(out double wsMb, out double peakMb)
            {
                if (TryGetWindowsProcessMemoryMb(out wsMb, out peakMb))
                {
                    return;
                }
                proc.Refresh();
                wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                peakMb = proc.PeakWorkingSet64 / (1024.0 * 1024.0);
            }

            try
            {
                // Ensure a clean starting slate before staging benchmark assets.
                RemoveBenchAssets(assetsBenchRel, assetsBenchFull);
                RilsCrateBuildPipeline.ClearBuildCache();
                // Pre-merge host manifest snapshot so baseline reflects normal Editor state.
                RilsEditorCompilerSession.GetMergedHostManifestBytes();
                RilsEditorCompilerSession.ReleaseIdleWorkerRuntimes();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                SampleMem(out res.baselineWsMb, out res.baselinePeakMb);

                if (!Directory.Exists(cfg.stagedDir))
                {
                    throw new DirectoryNotFoundException($"Staged benchmark dir not found: {cfg.stagedDir}");
                }

                // Move staged crates into Assets/_RilsBenchTmp (<1 ms rename on same volume).
                string? parentDir = Path.GetDirectoryName(assetsBenchFull);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }
                Directory.Move(cfg.stagedDir, assetsBenchFull);

                // Phase 1: Cold Unity AssetDatabase import (RilsScriptImporter + RilsProjectImporter + LMDB).
                var sw = Stopwatch.StartNew();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                sw.Stop();
                res.coldImportMs = sw.Elapsed.TotalMilliseconds;
                SampleMem(out res.wsAfterImportMb, out res.peakAfterImportMb);

                // Phase 2: Cold full multi-crate build (topological layers + per-job worker recycling).
                sw.Restart();
                RilsBuildAllSummary cold = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                    RilsBytecodePruneSetting.None,
                    logSummary: true);
                sw.Stop();
                res.coldBuildMs = sw.Elapsed.TotalMilliseconds;
                res.coldEntryCrates = cold.EntryCrateCount;
                res.coldLibCrates = cold.PureLibraryCrateCount;
                res.coldCacheHits = cold.CacheHitCount;
                res.coldFailed = cold.FailedCount;
                res.coldTotalBytecodeBytes = cold.TotalBytecodeBytes;
                res.activeWorkersAfterCold = RilsEditorCompilerSession.ActiveWorkerRuntimeCount;
                SampleMem(out res.wsAfterColdMb, out res.peakAfterColdMb);

                if (cold.FailedCount > 0)
                {
                    throw new InvalidOperationException($"Cold build reported {cold.FailedCount} failed crate(s).");
                }

                // Phase 3: Warm no-op build (O(N) BuildPassCrateCache + compact v8 .fp cache hits).
                sw.Restart();
                RilsBuildAllSummary warm = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                    RilsBytecodePruneSetting.None,
                    logSummary: false);
                sw.Stop();
                res.warmNoopMs = sw.Elapsed.TotalMilliseconds;
                res.warmNoopCacheHits = warm.CacheHitCount;

                // Phase 4: LeafEdit #1 (reimport 1 leaf .rils + compile on fresh warm shard).
                File.WriteAllText(cfg.leafEditTargetFullPath, cfg.leafEdit1Source, utf8);
                sw.Restart();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                sw.Stop();
                res.leaf1ReimportMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                RilsBuildAllSummary leaf1 = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                    RilsBytecodePruneSetting.None,
                    logSummary: false);
                sw.Stop();
                res.leaf1BuildMs = sw.Elapsed.TotalMilliseconds;
                res.leaf1CacheHits = leaf1.CacheHitCount;
                res.leaf1Failed = leaf1.FailedCount;
                res.activeWorkersAfterLeaf1 = RilsEditorCompilerSession.ActiveWorkerRuntimeCount;
                SampleMem(out res.wsAfterLeaf1Mb, out _);

                if (leaf1.FailedCount > 0)
                {
                    throw new InvalidOperationException($"LeafEdit #1 reported {leaf1.FailedCount} failed crate(s).");
                }

                // Phase 5: LeafEdit #2 (reimport 1 leaf .rils + compile on HOT warm shard).
                File.WriteAllText(cfg.leafEditTargetFullPath, cfg.leafEdit2Source, utf8);
                sw.Restart();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                sw.Stop();
                res.leaf2ReimportMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                RilsBuildAllSummary leaf2 = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                    RilsBytecodePruneSetting.None,
                    logSummary: false);
                sw.Stop();
                res.leaf2BuildMs = sw.Elapsed.TotalMilliseconds;
                res.leaf2CacheHits = leaf2.CacheHitCount;
                res.leaf2Failed = leaf2.FailedCount;
                res.activeWorkersAfterLeaf2 = RilsEditorCompilerSession.ActiveWorkerRuntimeCount;
                SampleMem(out res.wsAfterLeaf2Mb, out _);

                if (leaf2.FailedCount > 0)
                {
                    throw new InvalidOperationException($"LeafEdit #2 reported {leaf2.FailedCount} failed crate(s).");
                }

                // Phase 6: CoreEdit body-only (Early Cutoff across downstream layers).
                File.WriteAllText(cfg.coreEditTargetFullPath, cfg.coreEditBodySource, utf8);
                sw.Restart();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                sw.Stop();
                res.coreBodyReimportMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                RilsBuildAllSummary coreBody = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                    RilsBytecodePruneSetting.None,
                    logSummary: false);
                sw.Stop();
                res.coreBodyBuildMs = sw.Elapsed.TotalMilliseconds;
                res.coreBodyCacheHits = coreBody.CacheHitCount;
                res.coreBodyFailed = coreBody.FailedCount;
                res.activeWorkersAfterCoreBody = RilsEditorCompilerSession.ActiveWorkerRuntimeCount;
                SampleMem(out res.wsAfterCoreBodyMb, out res.peakAfterCoreBodyMb);

                if (coreBody.FailedCount > 0)
                {
                    throw new InvalidOperationException($"CoreEdit body-only reported {coreBody.FailedCount} failed crate(s).");
                }

                // Phase 7: Explicit worker reclamation check.
                RilsEditorCompilerSession.ReleaseIdleWorkerRuntimes();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                res.activeWorkersAfterReclaim = RilsEditorCompilerSession.ActiveWorkerRuntimeCount;
                SampleMem(out res.wsAfterReclaimMb, out _);

                res.succeeded = true;
            }
            catch (Exception ex)
            {
                res.succeeded = false;
                res.error = ex.ToString();
                Debug.LogError($"[RilsBatchBench] Failed: {ex}");
                throw;
            }
            finally
            {
                var cleanSw = Stopwatch.StartNew();
                try
                {
                    RemoveBenchAssets(assetsBenchRel, assetsBenchFull);
                    CleanupBenchArtifacts();
                    // Restore normal project artifacts + host.rilshm so Library/RilsBuild stays valid.
                    RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                        RilsProjectSettings.instance.EditorPruneMode,
                        logSummary: false);
                    RilsEditorCompilerSession.ReleaseIdleWorkerRuntimes();
                }
                catch (Exception cleanEx)
                {
                    Debug.LogWarning($"[RilsBatchBench] Cleanup warning: {cleanEx.Message}");
                }
                cleanSw.Stop();
                res.cleanupMs = cleanSw.Elapsed.TotalMilliseconds;

                string? outDir = Path.GetDirectoryName(outPath!);
                if (!string.IsNullOrEmpty(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }
                File.WriteAllText(outPath!, JsonUtility.ToJson(res, prettyPrint: true), utf8);
            }
        }

        private static void RemoveBenchAssets(string assetsBenchRel, string assetsBenchFull)
        {
            if (AssetDatabase.IsValidFolder(assetsBenchRel))
            {
                AssetDatabase.DeleteAsset(assetsBenchRel);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
            if (Directory.Exists(assetsBenchFull))
            {
                Directory.Delete(assetsBenchFull, recursive: true);
            }
            string metaPath = assetsBenchFull + ".meta";
            if (File.Exists(metaPath))
            {
                File.Delete(metaPath);
            }
        }

        private static void CleanupBenchArtifacts()
        {
            string buildRoot = RilsCrateBuildPipeline.EditorBuildOutputRoot;
            if (Directory.Exists(buildRoot))
            {
                foreach (string file in Directory.GetFiles(buildRoot, "bench_*"))
                {
                    File.Delete(file);
                }
            }
        }

        private static string? GetArgValue(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCounters
        {
            public uint cb;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
            public UIntPtr QuotaPeakPagedPoolUsage;
            public UIntPtr QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage;
            public UIntPtr QuotaNonPagedPoolUsage;
            public UIntPtr PagefileUsage;
            public UIntPtr PeakPagefileUsage;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool GetProcessMemoryInfo(
            IntPtr hProcess,
            out ProcessMemoryCounters counters,
            uint cb);

        private static bool TryGetWindowsProcessMemoryMb(out double wsMb, out double peakMb)
        {
            wsMb = 0.0;
            peakMb = 0.0;
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                return false;
            }
            try
            {
                uint size = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
                if (GetProcessMemoryInfo(GetCurrentProcess(), out ProcessMemoryCounters counters, size))
                {
                    wsMb = counters.WorkingSetSize.ToUInt64() / (1024.0 * 1024.0);
                    peakMb = counters.PeakWorkingSetSize.ToUInt64() / (1024.0 * 1024.0);
                    return true;
                }
            }
            catch
            {
                // Fallback to Process.WorkingSet64.
            }
            return false;
        }
    }
}
