#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Rils.CSharp;
using RilsForUnity;
using UnityEditor;

namespace Rils.Unity.Editor
{
    internal readonly struct RilsBatchCompileRequest
    {
        internal readonly string EntryFullPath;
        internal readonly string ShardKey;
        internal readonly RilsBytecodePruneSetting PruneSetting;
        internal readonly bool StripSymbols;
        internal readonly RilsGenericPolicy GenericPolicy;
        internal readonly bool IsDynamicCrate;
        internal readonly bool CollectBehaviourEntries;
        internal readonly bool RecycleRuntimeAfterJob;

        internal RilsBatchCompileRequest(
            string entryFullPath,
            string shardKey,
            RilsBytecodePruneSetting pruneSetting,
            bool stripSymbols = false,
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased,
            bool isDynamicCrate = false,
            bool collectBehaviourEntries = true,
            bool recycleRuntimeAfterJob = false)
        {
            EntryFullPath = entryFullPath;
            ShardKey = shardKey;
            PruneSetting = pruneSetting;
            StripSymbols = stripSymbols;
            GenericPolicy = genericPolicy;
            IsDynamicCrate = isDynamicCrate;
            CollectBehaviourEntries = collectBehaviourEntries;
            RecycleRuntimeAfterJob = recycleRuntimeAfterJob;
        }
    }

    internal readonly struct RilsBatchCompileResult
    {
        internal readonly bool Succeeded;
        internal readonly byte[] Bytecode;
        internal readonly IReadOnlyList<string> BehaviourEntries;
        internal readonly string HostUsageJson;
        internal readonly long ElapsedMilliseconds;
        internal readonly Exception? Error;

        internal RilsBatchCompileResult(
            bool succeeded,
            byte[] bytecode,
            IReadOnlyList<string> behaviourEntries,
            string hostUsageJson,
            long elapsedMilliseconds,
            Exception? error)
        {
            Succeeded = succeeded;
            Bytecode = bytecode;
            BehaviourEntries = behaviourEntries;
            HostUsageJson = hostUsageJson;
            ElapsedMilliseconds = elapsedMilliseconds;
            Error = error;
        }
    }

    /// Long-lived, deterministically sharded Editor compiler session.
    /// Keeps dedicated background worker threads — each owning a thread-pinned `RilsRuntime`
    /// and its native Tier 2 in-memory `IncrementalCompiler` — so multi-crate "Build All" runs
    /// compile dirty crates in parallel while single-crate edits always route back to the exact
    /// same warm shard (preserving `ModuleCache` and `FunctionUnitCache` hits).
    [InitializeOnLoad]
    internal static class RilsEditorCompilerSession
    {
        private static readonly string[] BehaviourKeepTraits =
        {
            "RilsBehaviour",
            "RilsPhysicsBehaviour",
            "OnEvent",
        };
        private static readonly object SessionLock = new object();

        // Match Rust's 8 MB default stack so deeply nested AST/type recursion never overflows on Windows.
        private const int WorkerStackBytes = 8 * 1024 * 1024;
        private static readonly int WorkerShardCount =
            Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2));

        // Automatically reclaim idle warm worker runtimes so Unity Editor memory returns to baseline
        // after the user finishes editing Rils scripts.
        internal const double IdleReclaimSeconds = 60.0;
        private const double IdleCheckIntervalSeconds = 5.0;

        private sealed class HostSessionSnapshot
        {
            internal readonly int Version;
            internal readonly string Signature;
            internal readonly byte[] MergedHostManifest;
            internal readonly string[] ConfiguredAssemblies;
            internal readonly string CacheDirectory;

            internal HostSessionSnapshot(
                int version,
                string signature,
                byte[] mergedHostManifest,
                string[] configuredAssemblies,
                string cacheDirectory)
            {
                Version = version;
                Signature = signature;
                MergedHostManifest = mergedHostManifest;
                ConfiguredAssemblies = configuredAssemblies;
                CacheDirectory = cacheDirectory;
            }
        }

        private sealed class CompileWorkItem
        {
            internal readonly bool ReclaimOnly;
            internal readonly HostSessionSnapshot? Snapshot;
            internal readonly string EntryFullPath;
            internal readonly RilsBytecodePruneSetting PruneSetting;
            internal readonly bool StripSymbols;
            internal readonly RilsGenericPolicy GenericPolicy;
            internal readonly bool IsDynamicCrate;
            internal readonly bool EnableInline;
            internal readonly bool CollectBehaviourEntries;
            internal readonly bool RecycleRuntimeAfterJob;
            internal readonly ManualResetEventSlim? Completed;
            internal RilsBatchCompileResult Result;

            internal CompileWorkItem(
                HostSessionSnapshot snapshot,
                string entryFullPath,
                RilsBytecodePruneSetting pruneSetting,
                bool stripSymbols,
                RilsGenericPolicy genericPolicy,
                bool isDynamicCrate,
                bool enableInline,
                bool collectBehaviourEntries,
                bool recycleRuntimeAfterJob)
            {
                ReclaimOnly = false;
                Snapshot = snapshot;
                EntryFullPath = entryFullPath;
                PruneSetting = pruneSetting;
                StripSymbols = stripSymbols;
                GenericPolicy = genericPolicy;
                IsDynamicCrate = isDynamicCrate;
                EnableInline = enableInline;
                CollectBehaviourEntries = collectBehaviourEntries;
                RecycleRuntimeAfterJob = recycleRuntimeAfterJob;
                Completed = new ManualResetEventSlim(false);
            }

            private CompileWorkItem(bool waitable)
            {
                ReclaimOnly = true;
                Snapshot = null;
                EntryFullPath = string.Empty;
                PruneSetting = RilsBytecodePruneSetting.None;
                StripSymbols = false;
                GenericPolicy = RilsGenericPolicy.PreferTypeErased;
                IsDynamicCrate = false;
                EnableInline = false;
                CollectBehaviourEntries = false;
                RecycleRuntimeAfterJob = true;
                Completed = waitable ? new ManualResetEventSlim(false) : null;
            }

            internal static CompileWorkItem CreateReclaim(bool waitable) => new CompileWorkItem(waitable);
        }

        private sealed class CompilerWorker : IDisposable
        {
            private readonly BlockingCollection<CompileWorkItem?> _queue =
                new BlockingCollection<CompileWorkItem?>();
            private readonly Thread _thread;
            private bool _disposed;

            internal CompilerWorker(int shardIndex)
            {
                _thread = new Thread(RunLoop, WorkerStackBytes)
                {
                    IsBackground = true,
                    Name = $"RilsCompilerWorker-{shardIndex}",
                };
                _thread.Start();
            }

            internal CompileWorkItem Enqueue(
                HostSessionSnapshot snapshot,
                string entryFullPath,
                RilsBytecodePruneSetting pruneSetting,
                bool stripSymbols = false,
                RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased,
                bool isDynamicCrate = false,
                bool enableInline = true,
                bool collectBehaviourEntries = true,
                bool recycleRuntimeAfterJob = false)
            {
                var item = new CompileWorkItem(
                    snapshot,
                    entryFullPath,
                    pruneSetting,
                    stripSymbols,
                    genericPolicy,
                    isDynamicCrate,
                    enableInline,
                    collectBehaviourEntries,
                    recycleRuntimeAfterJob);
                _queue.Add(item);
                return item;
            }

            internal CompileWorkItem? EnqueueReclaim(bool waitable)
            {
                if (_disposed) return null;
                var item = CompileWorkItem.CreateReclaim(waitable);
                try
                {
                    _queue.Add(item);
                    return item;
                }
                catch (InvalidOperationException)
                {
                    item.Completed?.Dispose();
                    return null;
                }
            }

            private void RunLoop()
            {
                RilsRuntime? runtime = null;
                RilsHostRegistry? hosts = null;
                int loadedVersion = -1;
                bool hasRuntime = false;

                void DisposeLocal()
                {
                    // Strict disposal order: RilsRuntime before RilsHostRegistry.
                    runtime?.Dispose();
                    runtime = null;
                    hosts?.Dispose();
                    hosts = null;
                    loadedVersion = -1;
                    if (hasRuntime)
                    {
                        hasRuntime = false;
                        Interlocked.Decrement(ref _activeRuntimeCount);
                    }
                }

                try
                {
                    foreach (CompileWorkItem? item in _queue.GetConsumingEnumerable())
                    {
                        if (item == null) break;

                        if (item.ReclaimOnly)
                        {
                            try
                            {
                                DisposeLocal();
                            }
                            finally
                            {
                                item.Completed?.Set();
                            }
                            continue;
                        }

                        var stopwatch = Stopwatch.StartNew();
                        try
                        {
                            HostSessionSnapshot snapshot = item.Snapshot!;
                            if (runtime == null || loadedVersion != snapshot.Version)
                            {
                                DisposeLocal();
                                CreateWorkerRuntime(snapshot, out runtime, out hosts);
                                loadedVersion = snapshot.Version;
                                hasRuntime = true;
                                Interlocked.Increment(ref _activeRuntimeCount);
                            }

                            runtime.SetPassOptions(new RilsPassOptions(
                                genericPolicy: item.GenericPolicy,
                                enableInline: item.EnableInline,
                                deferHostLinkValidation: true));

                            byte[] bytecode;
                            IReadOnlyList<string> behaviourEntries;
                            string hostUsageJson;
                            using (RilsModule module = item.IsDynamicCrate
                                       ? runtime.CompileDynamicCrateCached(
                                           item.EntryFullPath,
                                           snapshot.CacheDirectory)
                                       : runtime.CompileFileCached(
                                           item.EntryFullPath,
                                           snapshot.CacheDirectory))
                            {
                                behaviourEntries = item.CollectBehaviourEntries
                                    ? module.GetTraitImplementations("RilsBehaviour", null)
                                    : Array.Empty<string>();
                                if (item.IsDynamicCrate || item.PruneSetting == RilsBytecodePruneSetting.None)
                                {
                                    // Dynamic library crates already externalized dependency code & statics
                                    // and keep their own exports intact for cross-crate dynamic linking.
                                    hostUsageJson = module.ExportHostUsageJson();
                                    bytecode = item.StripSymbols
                                        ? module.GetStrippedBytecode()
                                        : module.GetBytecode();
                                }
                                else
                                {
                                    RilsPruneMode mode = item.PruneSetting == RilsBytecodePruneSetting.Executable
                                        ? RilsPruneMode.Executable
                                        : RilsPruneMode.Library;
                                    using (RilsModule pruned = module.Prune(
                                               mode,
                                               keepExports: null,
                                               keepTraits: BehaviourKeepTraits))
                                    {
                                        hostUsageJson = pruned.ExportHostUsageJson();
                                        bytecode = item.StripSymbols
                                            ? pruned.GetStrippedBytecode()
                                            : pruned.GetBytecode();
                                    }
                                }
                            }

                            stopwatch.Stop();
                            item.Result = new RilsBatchCompileResult(
                                succeeded: true,
                                bytecode: bytecode,
                                behaviourEntries: behaviourEntries,
                                hostUsageJson: hostUsageJson,
                                elapsedMilliseconds: stopwatch.ElapsedMilliseconds,
                                error: null);
                        }
                        catch (Exception ex)
                        {
                            stopwatch.Stop();
                            item.Result = new RilsBatchCompileResult(
                                succeeded: false,
                                bytecode: Array.Empty<byte>(),
                                behaviourEntries: Array.Empty<string>(),
                                hostUsageJson: string.Empty,
                                elapsedMilliseconds: stopwatch.ElapsedMilliseconds,
                                error: ex);
                        }
                        finally
                        {
                            if (item.RecycleRuntimeAfterJob)
                            {
                                DisposeLocal();
                            }
                            item.Completed?.Set();
                        }
                    }
                }
                finally
                {
                    DisposeLocal();
                }
            }

            private static void CreateWorkerRuntime(
                HostSessionSnapshot snapshot,
                out RilsRuntime runtime,
                out RilsHostRegistry? hosts)
            {
                var rt = new RilsRuntime();
                RilsHostRegistry? reg = null;
                try
                {
                    rt.AllowStandardLibrary();
                    if (snapshot.MergedHostManifest.Length != 0)
                    {
                        reg = new RilsHostRegistry(rt);
                        rt.RegisterHostManifest(snapshot.MergedHostManifest);
                        foreach (string assembly in snapshot.ConfiguredAssemblies)
                        {
                            rt.AllowCapability(
                                "unity.generated." +
                                UnityBindingManifestEmitter.SafeFileName(assembly).ToLowerInvariant());
                        }
                        UnityGeneratedBindingRegistry.AllowInstalledCapabilities(reg);
                        rt.FreezeHostRegistry();
                    }
                    runtime = rt;
                    hosts = reg;
                }
                catch
                {
                    rt.Dispose();
                    reg?.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    _queue.Add(null);
                    _queue.CompleteAdding();
                }
                catch (InvalidOperationException)
                {
                    // Already completed.
                }
                if (_thread.IsAlive)
                {
                    _thread.Join(5000);
                }
                _queue.Dispose();
            }
        }

        private static readonly CompilerWorker?[] Workers = new CompilerWorker?[WorkerShardCount];
        private static readonly Dictionary<string, int> ShardByKey =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static int _nextShard;
        private static HostSessionSnapshot? _snapshot;
        private static int _nextVersion;
        private static int _activeRuntimeCount;
        private static int _inFlightBatches;
        private static long _lastActivityUtcTicks;
        private static double _nextIdleCheckTime;

        internal static int ActiveWorkerRuntimeCount => Volatile.Read(ref _activeRuntimeCount);

        static RilsEditorCompilerSession()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= DisposeSession;
            AssemblyReloadEvents.beforeAssemblyReload += DisposeSession;
            EditorApplication.quitting -= DisposeSession;
            EditorApplication.quitting += DisposeSession;
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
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
            out IReadOnlyList<string> behaviourEntries,
            string? shardKey = null,
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased)
        {
            CompileEntry(
                entryFullPath,
                pruneSetting,
                out bytecode,
                out behaviourEntries,
                out _,
                shardKey,
                genericPolicy);
        }

        internal static void CompileEntry(
            string entryFullPath,
            RilsBytecodePruneSetting pruneSetting,
            out byte[] bytecode,
            out IReadOnlyList<string> behaviourEntries,
            out string hostUsageJson,
            string? shardKey = null,
            RilsGenericPolicy genericPolicy = RilsGenericPolicy.PreferTypeErased,
            bool isDynamicCrate = false)
        {
            RilsBatchCompileResult[] results = CompileBatch(new[]
            {
                new RilsBatchCompileRequest(
                    entryFullPath,
                    shardKey ?? entryFullPath,
                    pruneSetting,
                    stripSymbols: false,
                    genericPolicy: genericPolicy,
                    isDynamicCrate: isDynamicCrate),
            });
            RilsBatchCompileResult result = results[0];
            if (!result.Succeeded)
            {
                throw result.Error ?? new InvalidOperationException($"Failed to compile '{entryFullPath}'.");
            }
            bytecode = result.Bytecode;
            behaviourEntries = result.BehaviourEntries;
            hostUsageJson = result.HostUsageJson;
        }

        internal static RilsBatchCompileResult[] CompileBatch(
            IReadOnlyList<RilsBatchCompileRequest> requests)
        {
            if (requests.Count == 0)
            {
                return Array.Empty<RilsBatchCompileResult>();
            }

            Interlocked.Increment(ref _inFlightBatches);
            try
            {
                HostSessionSnapshot snapshot;
                CompilerWorker[] assignedWorkers = new CompilerWorker[requests.Count];
                lock (SessionLock)
                {
                    snapshot = EnsureSnapshotReadyLocked();
                    for (int i = 0; i < requests.Count; i++)
                    {
                        int shard = SelectShard(requests[i].ShardKey);
                        CompilerWorker? worker = Workers[shard];
                        if (worker == null)
                        {
                            worker = new CompilerWorker(shard);
                            Workers[shard] = worker;
                        }
                        assignedWorkers[i] = worker;
                    }
                }

                bool editorDisableInlining = RilsProjectSettings.instance.DebugDisableInlining;
                var items = new CompileWorkItem[requests.Count];
                for (int i = 0; i < requests.Count; i++)
                {
                    bool enableInline = requests[i].StripSymbols || !editorDisableInlining;
                    items[i] = assignedWorkers[i].Enqueue(
                        snapshot,
                        requests[i].EntryFullPath,
                        requests[i].PruneSetting,
                        requests[i].StripSymbols,
                        requests[i].GenericPolicy,
                        requests[i].IsDynamicCrate,
                        enableInline,
                        requests[i].CollectBehaviourEntries,
                        requests[i].RecycleRuntimeAfterJob);
                }

                var results = new RilsBatchCompileResult[requests.Count];
                for (int i = 0; i < items.Length; i++)
                {
                    items[i].Completed!.Wait();
                    results[i] = items[i].Result;
                    items[i].Completed!.Dispose();
                }
                return results;
            }
            finally
            {
                Volatile.Write(ref _lastActivityUtcTicks, DateTime.UtcNow.Ticks);
                Interlocked.Decrement(ref _inFlightBatches);
            }
        }

        /// Synchronously disposes native `RilsRuntime` + `RilsHostRegistry` instances held by all
        /// compiler worker threads (on each worker's owning thread) while keeping worker threads
        /// ready for subsequent compiles. Frees cold/warm native compiler RAM cleanly.
        internal static void ReleaseIdleWorkerRuntimes()
        {
            var liveWorkers = new List<CompilerWorker>(WorkerShardCount);
            lock (SessionLock)
            {
                for (int i = 0; i < Workers.Length; i++)
                {
                    if (Workers[i] != null)
                    {
                        liveWorkers.Add(Workers[i]!);
                    }
                }
            }

            if (liveWorkers.Count == 0)
            {
                return;
            }

            var items = new List<CompileWorkItem>(liveWorkers.Count);
            for (int i = 0; i < liveWorkers.Count; i++)
            {
                CompileWorkItem? item = liveWorkers[i].EnqueueReclaim(waitable: true);
                if (item != null)
                {
                    items.Add(item);
                }
            }

            for (int i = 0; i < items.Count; i++)
            {
                items[i].Completed!.Wait();
                items[i].Completed!.Dispose();
            }
        }

        private static void OnEditorUpdate()
        {
            if (Volatile.Read(ref _activeRuntimeCount) == 0
                || Volatile.Read(ref _inFlightBatches) > 0)
            {
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            if (now < _nextIdleCheckTime)
            {
                return;
            }
            _nextIdleCheckTime = now + IdleCheckIntervalSeconds;

            long lastTicks = Volatile.Read(ref _lastActivityUtcTicks);
            if (lastTicks == 0)
            {
                return;
            }

            double idleSeconds = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - lastTicks).TotalSeconds;
            if (idleSeconds < IdleReclaimSeconds)
            {
                return;
            }

            lock (SessionLock)
            {
                for (int i = 0; i < Workers.Length; i++)
                {
                    Workers[i]?.EnqueueReclaim(waitable: false);
                }
            }
        }

        internal static byte[] GetMergedHostManifestBytes()
        {
            lock (SessionLock)
            {
                HostSessionSnapshot snapshot = EnsureSnapshotReadyLocked();
                return snapshot.MergedHostManifest.Length == 0
                    ? Array.Empty<byte>()
                    : (byte[])snapshot.MergedHostManifest.Clone();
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
            for (int i = 0; i < Workers.Length; i++)
            {
                Workers[i]?.Dispose();
                Workers[i] = null;
            }
            ShardByKey.Clear();
            _nextShard = 0;
            _snapshot = null;
        }

        private static int SelectShard(string key)
        {
            if (ShardByKey.TryGetValue(key, out int existing))
            {
                return existing;
            }
            int assigned = _nextShard;
            _nextShard = (_nextShard + 1) % WorkerShardCount;
            ShardByKey[key] = assigned;
            return assigned;
        }

        private static HostSessionSnapshot EnsureSnapshotReadyLocked()
        {
            RoslynBindingManifestSynchronizer.EnsureSynchronized();
            UnityBindingConfiguration configuration = UnityBindingConfiguration.LoadProjectConfiguration();
            List<string> manifestFiles = FindHostManifestFiles(configuration.ManifestDirectory);
            string signature = ComputeManifestSignature(configuration.Assemblies, manifestFiles);

            if (_snapshot != null && string.Equals(_snapshot.Signature, signature, StringComparison.Ordinal))
            {
                return _snapshot;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
            string cacheDirectory = Path.Combine(projectRoot, ".rils", "cache");
            EnsureLocalRilsGitIgnore(projectRoot);

            byte[] mergedHostManifest;
            if (manifestFiles.Count != 0)
            {
                RoslynBindingManifestSynchronizer.InstallDiscoveredProviders();
                using var mergeRuntime = new RilsRuntime();
                mergeRuntime.AllowStandardLibrary();
                foreach (string manifestPath in manifestFiles)
                {
                    mergeRuntime.RegisterHostManifest(File.ReadAllBytes(manifestPath));
                }
                mergedHostManifest = mergeRuntime.GetHostManifest();
            }
            else
            {
                mergedHostManifest = Array.Empty<byte>();
            }

            _snapshot = new HostSessionSnapshot(
                version: ++_nextVersion,
                signature: signature,
                mergedHostManifest: mergedHostManifest,
                configuredAssemblies: configuration.Assemblies.ToArray(),
                cacheDirectory: cacheDirectory);
            return _snapshot;
        }

        private static List<string> FindHostManifestFiles(string relativeManifestDir)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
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
