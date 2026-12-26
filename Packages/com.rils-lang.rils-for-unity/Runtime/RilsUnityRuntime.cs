#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Rils.Unity
{
    /// Global shared Rils VM runtime for Unity Play Mode and Player sessions.
    /// Owns a single `RilsRuntime`, frozen `RilsHostRegistry`, shared `UnityObjectHandleTable`,
    /// context-aware output router, and cached `RilsModule` + `RilsInstance` per compiled
    /// `RilsProjectAsset` or standalone `RilsScriptAsset`.
    public sealed class RilsUnityRuntime : IDisposable
    {
        /// Pre-resolved O(1) trait method handles for one `RilsBehaviour` type inside a `LoadedProgram`.
        internal sealed class BehaviourMethodTable
        {
            internal readonly RilsTraitMethodHandle Awake;
            internal readonly RilsTraitMethodHandle Start;
            internal readonly RilsTraitMethodHandle Update;
            internal readonly RilsTraitMethodHandle OnDestroy;

            internal BehaviourMethodTable(
                RilsTraitMethodHandle awake,
                RilsTraitMethodHandle start,
                RilsTraitMethodHandle update,
                RilsTraitMethodHandle onDestroy)
            {
                Awake = awake;
                Start = start;
                Update = update;
                OnDestroy = onDestroy;
            }
        }

        internal sealed class LoadedProgram : IDisposable
        {
            private static readonly RilsHostParameter[] SingleGameObjectArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
            };

            private static readonly RilsHostParameter[] UpdateArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.F32),
            };

            private readonly Queue<Action> _deferred = new Queue<Action>();
            private readonly Dictionary<string, BehaviourMethodTable> _behaviourMethods =
                new Dictionary<string, BehaviourMethodTable>(StringComparer.Ordinal);
            private RilsBehaviour[] _updateBehaviours = Array.Empty<RilsBehaviour>();
            private RilsBatchCallItem2[] _updateBatchItems = Array.Empty<RilsBatchCallItem2>();
            private int _updateCount;
            private int _activeCallDepth;
            private bool _disposed;

            internal LoadedProgram(RilsModule module, RilsInstance instance)
            {
                Module = module;
                Instance = instance;
            }

            internal RilsModule Module { get; }
            internal RilsInstance Instance { get; }
            internal bool IsBusy => _activeCallDepth > 0;
            internal int ActiveUpdateCount => _updateCount;

            /// Registers an active `RilsBehaviour` for zero-GC batched `update(host, dt)` ticks.
            internal void RegisterUpdatable(
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle updateMethod,
                RilsValue selfValue)
            {
                if (_disposed || behaviour.UpdateSlotIndex >= 0 || behaviour.PendingUpdateAdd) return;
                if (_activeCallDepth > 0)
                {
                    behaviour.PendingUpdateAdd = true;
                    _deferred.Enqueue(() =>
                    {
                        behaviour.PendingUpdateAdd = false;
                        if (!behaviour.IsReleased && behaviour.isActiveAndEnabled)
                        {
                            RegisterUpdatable(behaviour, state, updateMethod, selfValue);
                        }
                    });
                    return;
                }

                if (_updateCount == _updateBehaviours.Length)
                {
                    int nextCapacity = _updateBehaviours.Length == 0 ? 16 : _updateBehaviours.Length * 2;
                    Array.Resize(ref _updateBehaviours, nextCapacity);
                    Array.Resize(ref _updateBatchItems, nextCapacity);
                }

                int index = _updateCount++;
                _updateBehaviours[index] = behaviour;
                _updateBatchItems[index] = new RilsBatchCallItem2(state, updateMethod, selfValue);
                behaviour.UpdateSlotIndex = index;
            }

            /// Unregisters a `RilsBehaviour` in O(1) via swap-remove.
            internal void UnregisterUpdatable(RilsBehaviour behaviour)
            {
                behaviour.PendingUpdateAdd = false;
                if (_disposed)
                {
                    behaviour.UpdateSlotIndex = -1;
                    return;
                }
                if (_activeCallDepth > 0)
                {
                    if (behaviour.UpdateSlotIndex >= 0)
                    {
                        _deferred.Enqueue(() => UnregisterUpdatable(behaviour));
                    }
                    return;
                }

                int index = behaviour.UpdateSlotIndex;
                if (index < 0 || index >= _updateCount || !ReferenceEquals(_updateBehaviours[index], behaviour))
                {
                    behaviour.UpdateSlotIndex = -1;
                    return;
                }

                int last = --_updateCount;
                if (index != last)
                {
                    RilsBehaviour moved = _updateBehaviours[last];
                    _updateBehaviours[index] = moved;
                    _updateBatchItems[index] = _updateBatchItems[last];
                    moved.UpdateSlotIndex = index;
                }
                _updateBehaviours[last] = null!;
                _updateBatchItems[last] = default;
                behaviour.UpdateSlotIndex = -1;
            }

            /// Executes all active `update(host, dt)` behaviours in this crate in a single native batch call.
            internal void TickUpdates(RilsUnityOutput output, RilsValue dtValue)
            {
                if (_disposed || _updateCount == 0) return;

                _activeCallDepth++;
                try
                {
                    int start = 0;
                    int total = _updateCount;
                    while (start < total && !_disposed)
                    {
                        bool ok = Instance.TryCallMethodBatch2(
                            _updateBatchItems,
                            start,
                            total - start,
                            dtValue,
                            out int failedOffset,
                            out Exception? error);
                        if (ok)
                        {
                            break;
                        }
                        int failedIndex = start + failedOffset;
                        if (failedIndex >= start && failedIndex < total)
                        {
                            RilsBehaviour failing = _updateBehaviours[failedIndex];
                            if (failing != null && error != null)
                            {
                                failing.ReportLifecycleError("update", error);
                            }
                            start = failedIndex + 1;
                        }
                        else
                        {
                            break;
                        }
                    }
                    output.Flush();
                }
                finally
                {
                    _activeCallDepth--;
                }

                DrainDeferred();
            }

            /// Resolves and caches O(1) `RilsBehaviour` trait handles once per entry type in this crate.
            internal BehaviourMethodTable GetOrResolveBehaviourMethods(string entryId)
            {
                if (_behaviourMethods.TryGetValue(entryId, out BehaviourMethodTable? cached))
                {
                    return cached;
                }
                var table = new BehaviourMethodTable(
                    Instance.ResolveTraitMethod(entryId, "RilsBehaviour", "awake", SingleGameObjectArgs),
                    Instance.ResolveTraitMethod(entryId, "RilsBehaviour", "start", SingleGameObjectArgs),
                    Instance.ResolveTraitMethod(entryId, "RilsBehaviour", "update", UpdateArgs),
                    Instance.ResolveTraitMethod(entryId, "RilsBehaviour", "on_destroy", SingleGameObjectArgs));
                _behaviourMethods[entryId] = table;
                return table;
            }

            /// Zero-GC fast path for 1-argument `RilsBehaviour` lifecycle hooks (`awake`/`start`/`on_destroy`).
            internal void InvokeMethod1(
                RilsUnityOutput output,
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle method,
                RilsValue arg0,
                string methodName)
            {
                if (_disposed) return;
                if (_activeCallDepth > 0)
                {
                    _deferred.Enqueue(() =>
                    {
                        if (!behaviour.IsReleased)
                        {
                            InvokeMethod1(output, behaviour, state, method, arg0, methodName);
                        }
                    });
                    return;
                }

                _activeCallDepth++;
                try
                {
                    using (output.PushContext(behaviour))
                    {
                        state.CallMethod(method, arg0);
                    }
                }
                catch (Exception exception)
                {
                    behaviour.ReportLifecycleError(methodName, exception);
                }
                finally
                {
                    _activeCallDepth--;
                }

                DrainDeferred();
            }

            /// Zero-GC fast path for 2-argument `RilsBehaviour` lifecycle hooks (`update(host, dt)`).
            internal void InvokeMethod2(
                RilsUnityOutput output,
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle method,
                RilsValue arg0,
                RilsValue arg1,
                string methodName)
            {
                if (_disposed) return;
                if (_activeCallDepth > 0)
                {
                    _deferred.Enqueue(() =>
                    {
                        if (!behaviour.IsReleased)
                        {
                            InvokeMethod2(output, behaviour, state, method, arg0, arg1, methodName);
                        }
                    });
                    return;
                }

                _activeCallDepth++;
                try
                {
                    using (output.PushContext(behaviour))
                    {
                        state.CallMethod(method, arg0, arg1);
                    }
                }
                catch (Exception exception)
                {
                    behaviour.ReportLifecycleError(methodName, exception);
                }
                finally
                {
                    _activeCallDepth--;
                }

                DrainDeferred();
            }

            internal void ExecuteOrDefer(
                RilsUnityOutput output,
                UnityEngine.Object? logContext,
                Action<RilsInstance> action,
                Action<Exception>? onError = null)
            {
                if (_disposed) return;
                if (_activeCallDepth > 0)
                {
                    _deferred.Enqueue(() => ExecuteOrDefer(output, logContext, action, onError));
                    return;
                }

                _activeCallDepth++;
                try
                {
                    using (output.PushContext(logContext))
                    {
                        action(Instance);
                    }
                }
                catch (Exception exception)
                {
                    if (onError != null) onError(exception);
                    else throw;
                }
                finally
                {
                    _activeCallDepth--;
                }

                DrainDeferred();
            }

            private void DrainDeferred()
            {
                if (_activeCallDepth == 0 && !_disposed)
                {
                    while (_deferred.Count > 0 && !_disposed)
                    {
                        Action next = _deferred.Dequeue();
                        next();
                    }
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                for (int i = 0; i < _updateCount; i++)
                {
                    if (_updateBehaviours[i] != null)
                    {
                        _updateBehaviours[i].UpdateSlotIndex = -1;
                    }
                }
                Array.Clear(_updateBehaviours, 0, _updateCount);
                Array.Clear(_updateBatchItems, 0, _updateCount);
                _updateCount = 0;
                _deferred.Clear();
                _behaviourMethods.Clear();
                Instance.Dispose();
                Module.Dispose();
            }
        }

        private static RilsUnityRuntime? _current;
        private static bool _hooksRegistered;
        private static bool _bindingsInstalled;
        private static bool _shuttingDown;
        private static readonly StreamingAssetsRilsArtifactProvider DefaultPlayerProvider =
            new StreamingAssetsRilsArtifactProvider();

        /// Optional custom artifact provider for hot-patching / Addressables / DLC loading.
        /// Checked before built-in Editor (`Library/RilsBuild/`) and Player (`StreamingAssets/RilsBuild/`) loaders.
        public static IRilsArtifactProvider? CustomArtifactProvider { get; set; }

#if UNITY_EDITOR
        internal delegate byte[]? EditorBytecodeResolver(RilsEntryAsset entry);
        internal delegate byte[]? EditorHostManifestResolver();

        internal static EditorBytecodeResolver? ResolveEditorBytecode { get; set; }
        internal static EditorHostManifestResolver? ResolveEditorHostManifest { get; set; }
#endif

        private readonly RilsRuntime _runtime;
        private readonly RilsHostRegistry _hosts;
        private readonly UnityObjectHandleTable _handles;
        private readonly RilsUnityOutput _output;
        private readonly Dictionary<int, LoadedProgram> _programs = new Dictionary<int, LoadedProgram>();
        private readonly List<LoadedProgram> _programList = new List<LoadedProgram>();
        private readonly HashSet<RilsBehaviour> _behaviours = new HashSet<RilsBehaviour>();
        private RilsUpdateManager? _updateManager;
        private bool _disposed;

        private RilsUnityRuntime(byte[]? explicitHostManifest)
        {
            EnsureBindingsInstalled();

            _runtime = new RilsRuntime();
            _handles = new UnityObjectHandleTable();
            _output = new RilsUnityOutput();

            _runtime.SetOutputHandler(_output.Write);
            _runtime.SetErrorOutputHandler(_output.WriteError);
            _runtime.SetHostValueFormatter((logicalType, value, spec) =>
                UnityGeneratedBindingRegistry.TryFormat(logicalType, value, spec, _handles));
            _runtime.AllowStandardLibrary();

            // Register the single shared project host manifest once for the whole runtime.
            byte[] hostManifest = explicitHostManifest != null && explicitHostManifest.Length != 0
                ? explicitHostManifest
                : LoadSharedHostManifest();
            if (hostManifest.Length != 0)
            {
                _runtime.RegisterHostManifest(hostManifest);
            }
            else
            {
                foreach (UnityGeneratedBindingRegistry.ManifestSnapshot snapshot in
                         UnityGeneratedBindingRegistry.GetManifestSnapshots())
                {
                    if (snapshot.Bytes.Length != 0)
                    {
                        _runtime.RegisterHostManifest(snapshot.Bytes);
                    }
                }
            }

            _hosts = new RilsHostRegistry(_runtime);
            if (!UnityGeneratedBindingRegistry.RegisterAll(_hosts, _handles))
            {
                _runtime.Dispose();
                _hosts.Dispose();
                _handles.Dispose();
                throw new InvalidOperationException(
                    "No generated Unity binding catalog is installed. " +
                    "Run 'Rils/Generate Unity Bindings' before entering Play Mode or building the Player.");
            }
            UnityNativeIntrinsicBinder.BindAll(_hosts);
            _hosts.Freeze();
        }

        public static RilsUnityRuntime? Current => _current;

        public static bool IsShuttingDown => _shuttingDown;

        public RilsRuntime NativeRuntime => _runtime;

        public UnityObjectHandleTable Handles => _handles;

        public int LoadedProgramCount => _programs.Count;

        public int ActiveBehaviourCount => _behaviours.Count;

        internal RilsUnityOutput Output => _output;

        public static RilsUnityRuntime GetOrCreate(byte[]? explicitHostManifest = null)
        {
            if (_shuttingDown)
            {
                throw new InvalidOperationException("RilsUnityRuntime is shutting down.");
            }
            EnsureHooksRegistered();
            if (_current == null || _current._disposed)
            {
                _current = new RilsUnityRuntime(explicitHostManifest);
            }
            return _current;
        }

        public static byte[] LoadBytecode(RilsEntryAsset entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            string artifactKey = entry.ArtifactKey;
            byte[]? custom = CustomArtifactProvider?.TryLoadBytecode(artifactKey);
            if (custom != null && custom.Length != 0)
            {
                return custom;
            }
#if UNITY_EDITOR
            byte[]? editorBytes = ResolveEditorBytecode?.Invoke(entry);
            if (editorBytes != null && editorBytes.Length != 0)
            {
                return editorBytes;
            }
#endif
            byte[]? playerBytes = DefaultPlayerProvider.TryLoadBytecode(artifactKey);
            if (playerBytes != null && playerBytes.Length != 0)
            {
                return playerBytes;
            }

            throw new InvalidOperationException(
                $"Compiled Rils bytecode artifact '{artifactKey}' for '{entry.SourceName}' could not be found. " +
                "Run 'Rils/Build All Entry Crates' in the Editor or ensure RilsPlayerBuildProcessor ran during Player build.");
        }

        public static byte[] LoadSharedHostManifest()
        {
            byte[]? custom = CustomArtifactProvider?.TryLoadHostManifest();
            if (custom != null && custom.Length != 0)
            {
                return custom;
            }
#if UNITY_EDITOR
            byte[]? editorBytes = ResolveEditorHostManifest?.Invoke();
            if (editorBytes != null && editorBytes.Length != 0)
            {
                return editorBytes;
            }
#endif
            return DefaultPlayerProvider.TryLoadHostManifest() ?? Array.Empty<byte>();
        }

        public static void Shutdown()
        {
            if (_current == null) return;
            _shuttingDown = true;
            try
            {
                _current.Dispose();
            }
            finally
            {
                _current = null;
                _shuttingDown = false;
            }
        }

        public RilsObjectHandle AcquireObjectHandle(UnityEngine.Object target) =>
            _handles.Acquire(target);

        public RilsInstance GetOrLoadInstance(RilsEntryAsset entry) =>
            GetOrLoadProgram(entry).Instance;

        internal LoadedProgram GetOrLoadProgram(RilsEntryAsset entry)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RilsUnityRuntime));
            UnityEngine.Object keyObject = entry.ProgramAsset;
            int key = keyObject.GetInstanceID();
            if (_programs.TryGetValue(key, out LoadedProgram? existing))
            {
                return existing;
            }

            RilsModule module = _runtime.LoadBytecode(entry.GetBytecode());
            try
            {
                module.ValidateHost();
                RilsInstance instance = module.CreateInstance();
                var loaded = new LoadedProgram(module, instance);
                _programs[key] = loaded;
                _programList.Add(loaded);
                return loaded;
            }
            catch
            {
                module.Dispose();
                throw;
            }
        }

        internal void RegisterBehaviour(RilsBehaviour behaviour) => _behaviours.Add(behaviour);

        internal void UnregisterBehaviour(RilsBehaviour behaviour) => _behaviours.Remove(behaviour);

        internal void EnsureUpdateManager()
        {
            if (_disposed || _updateManager != null) return;
            _updateManager = RilsUpdateManager.Create(this);
        }

        /// Ticks all active updatable `RilsBehaviour` instances across every loaded crate in
        /// contiguous native batches (called once per frame by `RilsUpdateManager`).
        public void TickUpdates(float deltaTime)
        {
            if (_disposed || _programList.Count == 0) return;
            RilsValue dtValue = RilsValue.From(deltaTime);
            for (int i = 0; i < _programList.Count && !_disposed; i++)
            {
                LoadedProgram program = _programList[i];
                if (program.ActiveUpdateCount > 0)
                {
                    program.TickUpdates(_output, dtValue);
                }
            }
        }

        public void PruneDestroyedHandles()
        {
            if (!_disposed)
            {
                _handles.PruneDestroyed();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_updateManager != null)
            {
                _updateManager.DestroyRunner();
                _updateManager = null;
            }

            // Release all live RilsScriptValues before disposing instances, modules, and runtime.
            if (_behaviours.Count > 0)
            {
                var snapshot = new List<RilsBehaviour>(_behaviours);
                _behaviours.Clear();
                foreach (RilsBehaviour behaviour in snapshot)
                {
                    if (behaviour != null)
                    {
                        behaviour.DetachFromRuntime();
                    }
                }
            }

            foreach (LoadedProgram program in _programs.Values)
            {
                program.Dispose();
            }
            _programs.Clear();
            _programList.Clear();

            _output.Flush();
            _runtime.Dispose();
            _hosts.Dispose();
            _handles.Dispose();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            Shutdown();
            _shuttingDown = false;
            EnsureHooksRegistered();
        }

        private static void EnsureHooksRegistered()
        {
            if (_hooksRegistered) return;
            _hooksRegistered = true;
            Application.quitting += Shutdown;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
#endif
        }

        private static void OnSceneUnloaded(Scene _)
        {
            _current?.PruneDestroyedHandles();
        }

#if UNITY_EDITOR
        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
            {
                Shutdown();
            }
        }
#endif

        /// Ensures both generated Unity binding catalogs and Roslyn project-local providers are
        /// installed even when Domain Reload is disabled or invoked from EditMode tools.
        internal static void EnsureBindingsInstalled()
        {
            if (_bindingsInstalled) return;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? catalogType = assembly.GetType(
                    "RilsForUnity.Generated.RilsGeneratedBindingCatalog",
                    throwOnError: false);
                MethodInfo? installMethod = catalogType?.GetMethod(
                    "Install",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                installMethod?.Invoke(null, null);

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
                    if (Activator.CreateInstance(attribute.ProviderType, nonPublic: true)
                        is IRilsGeneratedBindingProvider provider)
                    {
                        provider.Install();
                    }
                }
            }
            _bindingsInstalled = true;
        }
    }
}
