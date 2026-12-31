#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Rils.Unity
{
    public readonly struct RilsHotReloadResult
    {
        public readonly int ReloadedCount;
        public readonly int PreservedStateCount;
        public readonly int FailedCount;
        public readonly long ElapsedMilliseconds;
        public readonly string ErrorMessage;

        public RilsHotReloadResult(
            int reloadedCount,
            int preservedStateCount,
            int failedCount,
            long elapsedMilliseconds,
            string errorMessage)
        {
            ReloadedCount = reloadedCount;
            PreservedStateCount = preservedStateCount;
            FailedCount = failedCount;
            ElapsedMilliseconds = elapsedMilliseconds;
            ErrorMessage = errorMessage ?? string.Empty;
        }
    }

    /// Global shared Rils VM runtime for Unity Play Mode and Player sessions.
    /// Owns a single `RilsRuntime`, frozen `RilsHostRegistry`, shared `UnityObjectHandleTable`,
    /// context-aware output router, and cached `RilsModule` + `RilsInstance` per compiled
    /// `RilsProjectAsset` or standalone `RilsScriptAsset`.
    public sealed class RilsUnityRuntime : IDisposable
    {
        /// Pre-resolved O(1) trait method handles for one `RilsBehaviour` type inside a `LoadedProgram`.
        /// Un-overridden empty default methods are stored as invalid (`default`) so they incur zero runtime cost.
        internal sealed class BehaviourMethodTable
        {
            internal readonly RilsTraitMethodHandle Awake;
            internal readonly RilsTraitMethodHandle OnEnable;
            internal readonly RilsTraitMethodHandle Start;
            internal readonly RilsTraitMethodHandle Update;
            internal readonly RilsTraitMethodHandle FixedUpdate;
            internal readonly RilsTraitMethodHandle LateUpdate;
            internal readonly RilsTraitMethodHandle OnDisable;
            internal readonly RilsTraitMethodHandle OnDestroy;

            internal readonly RilsTraitMethodHandle OnTriggerEnter;
            internal readonly RilsTraitMethodHandle OnTriggerExit;
            internal readonly RilsTraitMethodHandle OnCollisionEnter;
            internal readonly RilsTraitMethodHandle OnCollisionExit;

            internal readonly RilsTraitMethodHandle OnEvent;
            internal readonly RilsTraitMethodHandle OnEventI32;
            internal readonly RilsTraitMethodHandle OnEventF32;
            internal readonly RilsTraitMethodHandle OnEventBool;
            internal readonly RilsTraitMethodHandle OnEventStr;
            internal readonly RilsTraitMethodHandle OnEventVec3;
            internal readonly RilsTraitMethodHandle OnEventObject;

            internal bool HasAnyPhysicsHook =>
                OnTriggerEnter.IsValid
                || OnTriggerExit.IsValid
                || OnCollisionEnter.IsValid
                || OnCollisionExit.IsValid;

            internal bool HasAnyEventHook =>
                OnEvent.IsValid
                || OnEventI32.IsValid
                || OnEventF32.IsValid
                || OnEventBool.IsValid
                || OnEventStr.IsValid
                || OnEventVec3.IsValid
                || OnEventObject.IsValid;

            internal BehaviourMethodTable(
                RilsTraitMethodHandle awake,
                RilsTraitMethodHandle onEnable,
                RilsTraitMethodHandle start,
                RilsTraitMethodHandle update,
                RilsTraitMethodHandle fixedUpdate,
                RilsTraitMethodHandle lateUpdate,
                RilsTraitMethodHandle onDisable,
                RilsTraitMethodHandle onDestroy,
                RilsTraitMethodHandle onTriggerEnter,
                RilsTraitMethodHandle onTriggerExit,
                RilsTraitMethodHandle onCollisionEnter,
                RilsTraitMethodHandle onCollisionExit,
                RilsTraitMethodHandle onEvent,
                RilsTraitMethodHandle onEventI32,
                RilsTraitMethodHandle onEventF32,
                RilsTraitMethodHandle onEventBool,
                RilsTraitMethodHandle onEventStr,
                RilsTraitMethodHandle onEventVec3,
                RilsTraitMethodHandle onEventObject)
            {
                Awake = awake;
                OnEnable = onEnable;
                Start = start;
                Update = update;
                FixedUpdate = fixedUpdate;
                LateUpdate = lateUpdate;
                OnDisable = onDisable;
                OnDestroy = onDestroy;
                OnTriggerEnter = onTriggerEnter;
                OnTriggerExit = onTriggerExit;
                OnCollisionEnter = onCollisionEnter;
                OnCollisionExit = onCollisionExit;
                OnEvent = onEvent;
                OnEventI32 = onEventI32;
                OnEventF32 = onEventF32;
                OnEventBool = onEventBool;
                OnEventStr = onEventStr;
                OnEventVec3 = onEventVec3;
                OnEventObject = onEventObject;
            }
        }

        internal enum TickPhase
        {
            Update = 0,
            FixedUpdate = 1,
            LateUpdate = 2,
        }

        internal sealed class LoadedProgram : IDisposable
        {
            private sealed class TickBatchQueue
            {
                internal RilsBehaviour[] Behaviours = Array.Empty<RilsBehaviour>();
                internal RilsBatchCallItem2[] Items = Array.Empty<RilsBatchCallItem2>();
                internal int Count;

                internal void Add(
                    RilsBehaviour behaviour,
                    int phaseIndex,
                    RilsScriptValue state,
                    RilsTraitMethodHandle method,
                    RilsValue selfValue)
                {
                    if (Count == Behaviours.Length)
                    {
                        int nextCapacity = Behaviours.Length == 0 ? 16 : Behaviours.Length * 2;
                        Array.Resize(ref Behaviours, nextCapacity);
                        Array.Resize(ref Items, nextCapacity);
                    }
                    int index = Count++;
                    Behaviours[index] = behaviour;
                    Items[index] = new RilsBatchCallItem2(state, method, selfValue);
                    behaviour.SetTickSlot(phaseIndex, index);
                }

                internal void Remove(RilsBehaviour behaviour, int phaseIndex)
                {
                    int index = behaviour.GetTickSlot(phaseIndex);
                    if (index < 0 || index >= Count || !ReferenceEquals(Behaviours[index], behaviour))
                    {
                        behaviour.SetTickSlot(phaseIndex, -1);
                        return;
                    }
                    int last = --Count;
                    if (index != last)
                    {
                        RilsBehaviour moved = Behaviours[last];
                        Behaviours[index] = moved;
                        Items[index] = Items[last];
                        moved.SetTickSlot(phaseIndex, index);
                    }
                    Behaviours[last] = null!;
                    Items[last] = default;
                    behaviour.SetTickSlot(phaseIndex, -1);
                }

                internal void Clear(int phaseIndex)
                {
                    for (int i = 0; i < Count; i++)
                    {
                        if (Behaviours[i] != null)
                        {
                            Behaviours[i].SetTickSlot(phaseIndex, -1);
                        }
                    }
                    Array.Clear(Behaviours, 0, Count);
                    Array.Clear(Items, 0, Count);
                    Count = 0;
                }
            }

            private static readonly RilsHostParameter[] SingleGameObjectArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
            };

            private static readonly RilsHostParameter[] UpdateArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.F32),
            };

            private static readonly RilsHostParameter[] TwoGameObjectArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
            };

            private static readonly RilsHostParameter[] EventArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
            };

            private static readonly RilsHostParameter[] EventI32Args =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
                new RilsHostParameter(RilsValueTag.I32),
            };

            private static readonly RilsHostParameter[] EventF32Args =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
                new RilsHostParameter(RilsValueTag.F32),
            };

            private static readonly RilsHostParameter[] EventBoolArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
                new RilsHostParameter(RilsValueTag.Bool),
            };

            private static readonly RilsHostParameter[] EventStrArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
                new RilsHostParameter(RilsValueTag.StrRef),
            };

            private static readonly RilsHostParameter[] EventVec3Args =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
                RilsHostParameter.NamedValue("unity_engine::Vector3"),
            };

            private static readonly RilsHostParameter[] EventObjectArgs =
            {
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
                new RilsHostParameter(RilsValueTag.StrRef),
                RilsHostParameter.NamedHandle("unity_engine::GameObject"),
            };

            private readonly RilsUnityRuntime _owner;
            private readonly Queue<Action> _deferred = new Queue<Action>();
            private readonly Dictionary<string, BehaviourMethodTable> _behaviourMethods =
                new Dictionary<string, BehaviourMethodTable>(StringComparer.Ordinal);
            private readonly Dictionary<(string EntryId, string EventType), RilsTraitMethodHandle> _typedEventMethods =
                new Dictionary<(string EntryId, string EventType), RilsTraitMethodHandle>();
            private readonly TickBatchQueue[] _queues =
            {
                new TickBatchQueue(),
                new TickBatchQueue(),
                new TickBatchQueue(),
            };
            private int _activeCallDepth;
            private bool _disposed;

            internal LoadedProgram(RilsUnityRuntime owner, RilsModule? module, RilsInstance instance)
            {
                _owner = owner;
                Module = module;
                Instance = instance;
            }

            internal RilsModule? Module { get; }
            internal RilsInstance Instance { get; }
            internal bool IsBusy => _activeCallDepth > 0;
            internal int ActiveUpdateCount => _queues[(int)TickPhase.Update].Count;
            internal int ActiveFixedUpdateCount => _queues[(int)TickPhase.FixedUpdate].Count;
            internal int ActiveLateUpdateCount => _queues[(int)TickPhase.LateUpdate].Count;

            internal void RegisterTickPhase(
                TickPhase phase,
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle method,
                RilsValue selfValue)
            {
                int idx = (int)phase;
                if (_disposed || !method.IsValid || behaviour.GetTickSlot(idx) >= 0 || behaviour.IsPendingTickAdd(idx))
                {
                    return;
                }
                if (_activeCallDepth > 0)
                {
                    behaviour.SetPendingTickAdd(idx, true);
                    _deferred.Enqueue(() =>
                    {
                        behaviour.SetPendingTickAdd(idx, false);
                        if (!behaviour.IsReleased && behaviour.isActiveAndEnabled)
                        {
                            RegisterTickPhase(phase, behaviour, state, method, selfValue);
                        }
                    });
                    return;
                }

                _queues[idx].Add(behaviour, idx, state, method, selfValue);
            }

            internal void UnregisterTickPhase(TickPhase phase, RilsBehaviour behaviour)
            {
                int idx = (int)phase;
                behaviour.SetPendingTickAdd(idx, false);
                if (_disposed)
                {
                    behaviour.SetTickSlot(idx, -1);
                    return;
                }
                if (_activeCallDepth > 0)
                {
                    if (behaviour.GetTickSlot(idx) >= 0)
                    {
                        _deferred.Enqueue(() => UnregisterTickPhase(phase, behaviour));
                    }
                    return;
                }

                _queues[idx].Remove(behaviour, idx);
            }

            internal void UnregisterAllTickPhases(RilsBehaviour behaviour)
            {
                UnregisterTickPhase(TickPhase.Update, behaviour);
                UnregisterTickPhase(TickPhase.FixedUpdate, behaviour);
                UnregisterTickPhase(TickPhase.LateUpdate, behaviour);
            }

            internal void TickPhaseBatch(TickPhase phase, RilsUnityOutput output, RilsValue dtValue)
            {
                int idx = (int)phase;
                TickBatchQueue queue = _queues[idx];
                if (_disposed || queue.Count == 0) return;

                string methodLabel = phase switch
                {
                    TickPhase.Update => "update",
                    TickPhase.FixedUpdate => "fixed_update",
                    TickPhase.LateUpdate => "late_update",
                    _ => "update",
                };

                _activeCallDepth++;
                _owner.EnterVmCall();
                try
                {
                    int total = queue.Count;
                    if (RilsDiagnosticsHub.DeepProfilingEnabled)
                    {
                        for (int i = 0; i < total && !_disposed; i++)
                        {
                            RilsBehaviour b = queue.Behaviours[i];
                            if (b == null || b.IsReleased) continue;
                            string entryId = b.Entry != null ? b.Entry.EntryId : string.Empty;
                            global::Unity.Profiling.ProfilerMarker marker =
                                RilsDiagnosticsHub.GetOrCreateEntryMarker(entryId, methodLabel);
                            long itemStart = Stopwatch.GetTimestamp();
                            using (marker.Auto())
                            {
                                bool ok = Instance.TryCallMethodBatch2(
                                    queue.Items,
                                    i,
                                    1,
                                    dtValue,
                                    out _,
                                    out Exception? error);
                                if (!ok && error != null)
                                {
                                    b.ReportLifecycleError(methodLabel, error);
                                }
                            }
                            double itemMs = (Stopwatch.GetTimestamp() - itemStart) * (1000.0 / Stopwatch.Frequency);
                            RilsDiagnosticsHub.RecordEntryTiming(b, methodLabel, itemMs);
                        }
                    }
                    else
                    {
                        int start = 0;
                        while (start < total && !_disposed)
                        {
                            bool ok = Instance.TryCallMethodBatch2(
                                queue.Items,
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
                                RilsBehaviour failing = queue.Behaviours[failedIndex];
                                if (failing != null && error != null)
                                {
                                    failing.ReportLifecycleError(methodLabel, error);
                                }
                                start = failedIndex + 1;
                            }
                            else
                            {
                                break;
                            }
                        }
                    }
                    output.Flush();
                }
                finally
                {
                    _activeCallDepth--;
                    _owner.ExitVmCall();
                }

                DrainDeferred();
            }

            /// Resolves and caches O(1) `RilsBehaviour` & optional `RilsPhysicsBehaviour` trait handles
            /// once per entry type in this crate, eliding empty default no-op methods.
            internal BehaviourMethodTable GetOrResolveBehaviourMethods(string entryId)
            {
                if (_behaviourMethods.TryGetValue(entryId, out BehaviourMethodTable? cached))
                {
                    return cached;
                }
                var table = new BehaviourMethodTable(
                    awake: ResolveActiveMethod(entryId, "RilsBehaviour", "awake", SingleGameObjectArgs),
                    onEnable: ResolveActiveMethod(entryId, "RilsBehaviour", "on_enable", SingleGameObjectArgs),
                    start: ResolveActiveMethod(entryId, "RilsBehaviour", "start", SingleGameObjectArgs),
                    update: ResolveActiveMethod(entryId, "RilsBehaviour", "update", UpdateArgs),
                    fixedUpdate: ResolveActiveMethod(entryId, "RilsBehaviour", "fixed_update", UpdateArgs),
                    lateUpdate: ResolveActiveMethod(entryId, "RilsBehaviour", "late_update", UpdateArgs),
                    onDisable: ResolveActiveMethod(entryId, "RilsBehaviour", "on_disable", SingleGameObjectArgs),
                    onDestroy: ResolveActiveMethod(entryId, "RilsBehaviour", "on_destroy", SingleGameObjectArgs),
                    onTriggerEnter: ResolveActiveMethod(entryId, "RilsPhysicsBehaviour", "on_trigger_enter", TwoGameObjectArgs),
                    onTriggerExit: ResolveActiveMethod(entryId, "RilsPhysicsBehaviour", "on_trigger_exit", TwoGameObjectArgs),
                    onCollisionEnter: ResolveActiveMethod(entryId, "RilsPhysicsBehaviour", "on_collision_enter", TwoGameObjectArgs),
                    onCollisionExit: ResolveActiveMethod(entryId, "RilsPhysicsBehaviour", "on_collision_exit", TwoGameObjectArgs),
                    onEvent: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event", EventArgs),
                    onEventI32: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event_i32", EventI32Args),
                    onEventF32: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event_f32", EventF32Args),
                    onEventBool: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event_bool", EventBoolArgs),
                    onEventStr: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event_str", EventStrArgs),
                    onEventVec3: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event_vec3", EventVec3Args),
                    onEventObject: ResolveActiveMethod(entryId, "RilsEventReceiver", "on_event_object", EventObjectArgs));
                _behaviourMethods[entryId] = table;
                return table;
            }

            private RilsTraitMethodHandle ResolveActiveMethod(
                string entryId,
                string traitName,
                string methodName,
                RilsHostParameter[] argTypes)
            {
                if (!Instance.TryResolveTraitMethod(entryId, traitName, methodName, argTypes, out RilsTraitMethodHandle handle))
                {
                    return default;
                }
                return Instance.IsTraitMethodNoop(handle) ? default : handle;
            }

            /// Lazily resolves and caches `OnEvent<eventTypeName>::on_event(&mut self, host, &E)`
            /// for a given behaviour `entryId`. Returns an invalid handle (also cached) when the
            /// behaviour does not implement `OnEvent<eventTypeName>`.
            internal RilsTraitMethodHandle GetOrResolveTypedEventMethod(string entryId, string eventTypeName)
            {
                var key = (entryId, eventTypeName);
                if (_typedEventMethods.TryGetValue(key, out RilsTraitMethodHandle cached))
                {
                    return cached;
                }
                RilsTraitMethodHandle resolved = default;
                if (Instance.TryResolveTraitMethodWithRefPayload(
                        entryId,
                        $"OnEvent<{eventTypeName}>",
                        "on_event",
                        SingleGameObjectArgs,
                        out RilsTraitMethodHandle handle)
                    && !Instance.IsTraitMethodNoop(handle))
                {
                    resolved = handle;
                }
                _typedEventMethods[key] = resolved;
                return resolved;
            }

            /// Zero-copy invocation of `OnEvent<E>::on_event(&mut self, host, &E)`.
            internal void InvokeTypedEvent(
                RilsUnityOutput output,
                RilsUnityRuntime runtime,
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle method,
                RilsValue hostValue,
                ulong payloadHandle,
                string eventTypeName)
            {
                if (_disposed) return;
                _activeCallDepth++;
                _owner.EnterVmCall();
                long startTicks = Stopwatch.GetTimestamp();
                try
                {
                    using (RilsDiagnosticsHub.EventDispatchMarker.Auto())
                    using (runtime.PushActiveBehaviour(behaviour))
                    using (output.PushContext(behaviour))
                    {
                        state.CallMethodWithRefPayload(method, hostValue, payloadHandle);
                    }
                }
                catch (Exception exception)
                {
                    behaviour.ReportLifecycleError($"OnEvent<{eventTypeName}>::on_event", exception);
                }
                finally
                {
                    double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * (1000.0 / Stopwatch.Frequency);
                    RilsDiagnosticsHub.RecordEntryTiming(behaviour, "event", elapsedMs);
                    _activeCallDepth--;
                    _owner.ExitVmCall();
                }

                DrainDeferred();
            }

            /// Zero-GC fast path for 1-argument `RilsBehaviour` lifecycle hooks (`awake`/`start`/`on_destroy`).
            internal void InvokeMethod1(
                RilsUnityOutput output,
                RilsUnityRuntime runtime,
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
                            InvokeMethod1(output, runtime, behaviour, state, method, arg0, methodName);
                        }
                    });
                    return;
                }

                _activeCallDepth++;
                _owner.EnterVmCall();
                long startTicks = Stopwatch.GetTimestamp();
                try
                {
                    using (runtime.PushActiveBehaviour(behaviour))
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
                    double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * (1000.0 / Stopwatch.Frequency);
                    RilsDiagnosticsHub.RecordEntryTiming(behaviour, methodName, elapsedMs);
                    _activeCallDepth--;
                    _owner.ExitVmCall();
                }

                DrainDeferred();
            }

            /// Zero-GC fast path for 2-argument `RilsBehaviour` lifecycle hooks (`update(host, dt)`).
            internal void InvokeMethod2(
                RilsUnityOutput output,
                RilsUnityRuntime runtime,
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
                            InvokeMethod2(output, runtime, behaviour, state, method, arg0, arg1, methodName);
                        }
                    });
                    return;
                }

                _activeCallDepth++;
                _owner.EnterVmCall();
                try
                {
                    using (runtime.PushActiveBehaviour(behaviour))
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
                    _owner.ExitVmCall();
                }

                DrainDeferred();
            }

            /// Synchronous re-entrant invocation for 2-argument `RilsEventReceiver::on_event`.
            internal void InvokeEvent2(
                RilsUnityOutput output,
                RilsUnityRuntime runtime,
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle method,
                RilsValue arg0,
                RilsValue arg1,
                string methodName)
            {
                if (_disposed) return;
                _activeCallDepth++;
                _owner.EnterVmCall();
                long startTicks = Stopwatch.GetTimestamp();
                try
                {
                    using (RilsDiagnosticsHub.EventDispatchMarker.Auto())
                    using (runtime.PushActiveBehaviour(behaviour))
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
                    double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * (1000.0 / Stopwatch.Frequency);
                    RilsDiagnosticsHub.RecordEntryTiming(behaviour, "event", elapsedMs);
                    _activeCallDepth--;
                    _owner.ExitVmCall();
                }

                DrainDeferred();
            }

            /// Synchronous re-entrant invocation for 3-argument `RilsEventReceiver::on_event_*`.
            internal void InvokeEvent3(
                RilsUnityOutput output,
                RilsUnityRuntime runtime,
                RilsBehaviour behaviour,
                RilsScriptValue state,
                RilsTraitMethodHandle method,
                RilsValue arg0,
                RilsValue arg1,
                RilsValue arg2,
                string methodName)
            {
                if (_disposed) return;
                _activeCallDepth++;
                _owner.EnterVmCall();
                long startTicks = Stopwatch.GetTimestamp();
                try
                {
                    using (RilsDiagnosticsHub.EventDispatchMarker.Auto())
                    using (runtime.PushActiveBehaviour(behaviour))
                    using (output.PushContext(behaviour))
                    {
                        state.CallMethod(method, arg0, arg1, arg2);
                    }
                }
                catch (Exception exception)
                {
                    behaviour.ReportLifecycleError(methodName, exception);
                }
                finally
                {
                    double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * (1000.0 / Stopwatch.Frequency);
                    RilsDiagnosticsHub.RecordEntryTiming(behaviour, "event", elapsedMs);
                    _activeCallDepth--;
                    _owner.ExitVmCall();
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
                _owner.EnterVmCall();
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
                    _owner.ExitVmCall();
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
                    if (!_owner.IsExecutingRils && !_disposed)
                    {
                        _owner.EventBus.FlushDeferred();
                    }
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                for (int phase = 0; phase < _queues.Length; phase++)
                {
                    _queues[phase].Clear(phase);
                }
                _deferred.Clear();
                _behaviourMethods.Clear();
                Instance.Dispose();
                Module?.Dispose();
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
        internal delegate byte[]? EditorBytecodeKeyResolver(string artifactKey);
        internal delegate byte[]? EditorHostManifestResolver();

        internal static EditorBytecodeResolver? ResolveEditorBytecode { get; set; }
        internal static EditorBytecodeKeyResolver? ResolveEditorBytecodeByArtifactKey { get; set; }
        internal static EditorHostManifestResolver? ResolveEditorHostManifest { get; set; }
        internal static Action<RilsHostRegistry, UnityObjectHandleTable>? RegisterEditorDynamicBindings { get; set; }
#endif

        internal readonly struct ActiveBehaviourScope : IDisposable
        {
            private readonly RilsUnityRuntime _runtime;

            internal ActiveBehaviourScope(RilsUnityRuntime runtime, RilsBehaviour behaviour)
            {
                _runtime = runtime;
                _runtime._activeBehaviourStack.Add(behaviour);
            }

            public void Dispose()
            {
                int count = _runtime._activeBehaviourStack.Count;
                if (count > 0)
                {
                    _runtime._activeBehaviourStack.RemoveAt(count - 1);
                }
            }
        }

        private readonly RilsRuntime _runtime;
        private readonly RilsHostRegistry _hosts;
        private readonly UnityObjectHandleTable _handles;
        private readonly RilsUnityOutput _output;
        private readonly RilsEventBusState _eventBus;
        private LoadedProgram? _crateSession;
        private readonly HashSet<string> _loadedCrates = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<int, LoadedProgram> _programs = new Dictionary<int, LoadedProgram>();
        private readonly List<LoadedProgram> _programList = new List<LoadedProgram>();
        private readonly HashSet<RilsBehaviour> _behaviours = new HashSet<RilsBehaviour>();
        private readonly Dictionary<ulong, RilsBehaviour> _behavioursByHandle =
            new Dictionary<ulong, RilsBehaviour>();
        private readonly Dictionary<int, List<RilsBehaviour>> _behavioursByGameObjectId =
            new Dictionary<int, List<RilsBehaviour>>();
        private readonly Dictionary<RilsBehaviour, int> _behaviourGameObjectIds =
            new Dictionary<RilsBehaviour, int>();
        private readonly List<RilsBehaviour> _activeBehaviourStack = new List<RilsBehaviour>(8);
        private int _vmCallDepth;
        private RilsUpdateManager? _updateManager;
        private bool _disposed;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private RilsDapServer? _dapServer;

        /// Controls whether the embedded DAP TCP debugger server starts automatically for new runtimes.
        public static bool EnableDebuggerServer { get; set; } = true;

        /// TCP port used by the embedded DAP debugger server (default 27910).
        public static int DebuggerPort { get; set; } = RilsDapServer.DefaultPort;

        /// Active embedded DAP debugger server, if running.
        public RilsDapServer? DapServer => _dapServer;
#endif

        internal bool IsExecutingRils => _vmCallDepth > 0;

        internal void EnterVmCall() => _vmCallDepth++;

        internal void ExitVmCall()
        {
            if (_vmCallDepth > 0) _vmCallDepth--;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private RilsUnityRuntime(byte[]? explicitHostManifest, RilsDapServer? inheritedDapServer = null)
#else
        private RilsUnityRuntime(byte[]? explicitHostManifest)
#endif
        {
            EnsureBindingsInstalled();

            _runtime = new RilsRuntime();
            _handles = new UnityObjectHandleTable();
            _output = new RilsUnityOutput();
            _eventBus = new RilsEventBusState(this);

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
#if UNITY_EDITOR
            RegisterEditorDynamicBindings?.Invoke(_hosts, _handles);
#endif
            UnityNativeIntrinsicBinder.BindAll(_hosts);
            _hosts.Freeze();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (inheritedDapServer != null)
            {
                _dapServer = inheritedDapServer;
                _dapServer.RebindController(_runtime.Debugger);
            }
            else if (EnableDebuggerServer)
            {
                try
                {
#if UNITY_EDITOR
                    IPAddress bindAddress = IPAddress.Loopback;
                    string? projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
#else
                    IPAddress bindAddress = IPAddress.Any;
                    string? projectRoot = null;
#endif
                    _dapServer = new RilsDapServer(_runtime.Debugger, bindAddress, DebuggerPort, projectRoot);
                    _dapServer.Start();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RilsDebugger] Failed to start DAP server on port {DebuggerPort}: {ex.Message}");
                    _dapServer?.Dispose();
                    _dapServer = null;
                }
            }
#endif
        }

        public static RilsUnityRuntime? Current => _current != null && !_current._disposed ? _current : null;

        public static bool HasActiveInstance => _current != null && !_current._disposed;

        public static int HotReloadGeneration => _hotReloadGeneration;

        public static bool IsShuttingDown => _shuttingDown;

        public RilsRuntime NativeRuntime => _runtime;

        public UnityObjectHandleTable Handles => _handles;

        public int LoadedProgramCount => _programList.Count;

        public int LoadedCrateCount => _loadedCrates.Count;

        public RilsInstance? SharedCrateSession => _crateSession?.Instance;

        /// Returns the active `RilsInstance` suitable for creating or inspecting typed event payloads
        /// (prefers the shared single-VM crate session, falling back to the first loaded standalone program).
        internal RilsInstance? ResolveEventInstance(string? eventTypeName = null)
        {
            if (_crateSession != null && !_crateSession.Instance.IsDisposed)
            {
                if (string.IsNullOrEmpty(eventTypeName)
                    || _crateSession.Instance.TryGetTypeFieldsJson(eventTypeName!, out _))
                {
                    return _crateSession.Instance;
                }
            }
            for (int i = 0; i < _programList.Count; i++)
            {
                RilsInstance inst = _programList[i].Instance;
                if (inst.IsDisposed) continue;
                if (string.IsNullOrEmpty(eventTypeName)
                    || inst.TryGetTypeFieldsJson(eventTypeName!, out _))
                {
                    return inst;
                }
            }
            return _crateSession != null && !_crateSession.Instance.IsDisposed
                ? _crateSession.Instance
                : (_programList.Count > 0 && !_programList[0].Instance.IsDisposed ? _programList[0].Instance : null);
        }

        public int ActiveBehaviourCount => _behaviours.Count;

        internal IReadOnlyCollection<RilsBehaviour> ActiveBehaviours => _behaviours;

        public int ActiveUpdateCount
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _programList.Count; i++) total += _programList[i].ActiveUpdateCount;
                return total;
            }
        }

        public int ActiveFixedUpdateCount
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _programList.Count; i++) total += _programList[i].ActiveFixedUpdateCount;
                return total;
            }
        }

        private double _lastUpdateMs;
        private double _lastFixedUpdateMs;
        private double _lastLateUpdateMs;
        private static int _hotReloadGeneration;

        public double LastUpdateMs => _lastUpdateMs;

        public double LastFixedUpdateMs => _lastFixedUpdateMs;

        public double LastLateUpdateMs => _lastLateUpdateMs;

        public List<RilsBehaviour> SnapshotActiveBehaviours()
        {
            var result = new List<RilsBehaviour>(_behaviours.Count);
            foreach (RilsBehaviour behaviour in _behaviours)
            {
                if (behaviour != null)
                {
                    result.Add(behaviour);
                }
            }
            return result;
        }

        public int ActiveLateUpdateCount
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _programList.Count; i++) total += _programList[i].ActiveLateUpdateCount;
                return total;
            }
        }

        internal RilsUnityOutput Output => _output;

        internal RilsEventBusState EventBus => _eventBus;

        internal RilsBehaviour? ActiveBehaviour =>
            _activeBehaviourStack.Count > 0 ? _activeBehaviourStack[_activeBehaviourStack.Count - 1] : null;

        internal ActiveBehaviourScope PushActiveBehaviour(RilsBehaviour behaviour) =>
            new ActiveBehaviourScope(this, behaviour);

        internal void RegisterBehaviourHandle(ulong handle, RilsBehaviour behaviour)
        {
            if (handle != 0UL && behaviour != null)
            {
                _behavioursByHandle[handle] = behaviour;
            }
        }

        internal void UnregisterBehaviourHandle(ulong handle, RilsBehaviour behaviour)
        {
            if (handle != 0UL
                && _behavioursByHandle.TryGetValue(handle, out RilsBehaviour? current)
                && ReferenceEquals(current, behaviour))
            {
                _behavioursByHandle.Remove(handle);
            }
        }

        internal bool TryGetBehaviourByHandle(ulong handle, out RilsBehaviour? behaviour) =>
            _behavioursByHandle.TryGetValue(handle, out behaviour);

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

        /// Computes the canonical artifact key (`<crate_name>.rilsbc`) for a library crate.
        public static string ComputeCrateArtifactKey(string crateName)
        {
            if (string.IsNullOrWhiteSpace(crateName))
            {
                return "rils_crate.rilsbc";
            }
            var sb = new System.Text.StringBuilder(crateName.Length + 8);
            for (int i = 0; i < crateName.Length; i++)
            {
                char ch = crateName[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_')
                {
                    sb.Append(ch);
                }
                else
                {
                    sb.Append('_');
                }
            }
            if (sb.Length == 0 || (sb[0] >= '0' && sb[0] <= '9'))
            {
                sb.Insert(0, '_');
            }
            sb.Append(".rilsbc");
            return sb.ToString();
        }

        public static byte[] LoadBytecodeByArtifactKey(string artifactKey, RilsEntryAsset? entryHint = null)
        {
            if (string.IsNullOrWhiteSpace(artifactKey))
            {
                throw new ArgumentException("Artifact key cannot be empty.", nameof(artifactKey));
            }
            byte[]? custom = CustomArtifactProvider?.TryLoadBytecode(artifactKey);
            if (custom != null && custom.Length != 0)
            {
                return custom;
            }
#if UNITY_EDITOR
            byte[]? editorBytes = entryHint != null
                ? ResolveEditorBytecode?.Invoke(entryHint)
                : ResolveEditorBytecodeByArtifactKey?.Invoke(artifactKey);
            if ((editorBytes == null || editorBytes.Length == 0) && entryHint != null)
            {
                editorBytes = ResolveEditorBytecodeByArtifactKey?.Invoke(artifactKey);
            }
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

            string hint = entryHint != null ? $" for '{entryHint.SourceName}'" : string.Empty;
            throw new InvalidOperationException(
                $"Compiled Rils bytecode artifact '{artifactKey}'{hint} could not be found. " +
                "Run 'Rils/Build All Entry Crates' in the Editor or ensure RilsPlayerBuildProcessor ran during Player build.");
        }

        public static byte[] LoadBytecode(RilsEntryAsset entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            return LoadBytecodeByArtifactKey(entry.ArtifactKey, entry);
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

        /// Ensures `crateName` and all of its transitive dependency crates are dynamically linked
        /// into the single shared crate VM session, returning that shared `RilsInstance`.
        public RilsInstance EnsureCrateLoaded(string crateName)
        {
            if (string.IsNullOrWhiteSpace(crateName))
            {
                throw new ArgumentException("Crate name cannot be empty.", nameof(crateName));
            }
            if (_disposed) throw new ObjectDisposedException(nameof(RilsUnityRuntime));
            LoadedProgram session = EnsureCrateSession();
            var loadingStack = new HashSet<string>(StringComparer.Ordinal);
            LoadCrateRecursive(session, crateName, ComputeCrateArtifactKey(crateName), null, loadingStack);
            return session.Instance;
        }

        internal LoadedProgram GetOrLoadProgram(RilsEntryAsset entry)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RilsUnityRuntime));
            if (entry.IsProjectBacked && entry.Project != null)
            {
                LoadedProgram session = EnsureCrateSession();
                string crateName = entry.Project.ProjectName;
                string artifactKey = !string.IsNullOrWhiteSpace(entry.ArtifactKey)
                    ? entry.ArtifactKey
                    : ComputeCrateArtifactKey(crateName);
                if (!_loadedCrates.Contains(crateName))
                {
                    var loadingStack = new HashSet<string>(StringComparer.Ordinal);
                    LoadCrateRecursive(session, crateName, artifactKey, entry, loadingStack);
                }
                return session;
            }

            // Legacy standalone single-file `.rils` script path.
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
                var loaded = new LoadedProgram(this, module, instance);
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

        private LoadedProgram EnsureCrateSession()
        {
            if (_crateSession != null)
            {
                return _crateSession;
            }
            RilsInstance sessionInstance = _runtime.CreateSession();
            _crateSession = new LoadedProgram(this, module: null, sessionInstance);
            _programList.Add(_crateSession);
            return _crateSession;
        }

        private void LoadCrateRecursive(
            LoadedProgram session,
            string crateName,
            string artifactKey,
            RilsEntryAsset? entryHint,
            HashSet<string> loadingStack)
        {
            if (_loadedCrates.Contains(crateName))
            {
                return;
            }
            if (!loadingStack.Add(crateName))
            {
                throw new InvalidOperationException(
                    $"Circular Rils crate dependency detected involving '{crateName}'.");
            }
            try
            {
                byte[] bytes = LoadBytecodeByArtifactKey(artifactKey, entryHint);
                using (RilsModule module = _runtime.LoadBytecode(bytes))
                {
                    module.ValidateHost();
                    RilsModuleLinkageInfo linkage = module.GetLinkageInfo();
                    if (!linkage.IsDynamic)
                    {
                        throw new InvalidOperationException(
                            $"Bytecode artifact '{artifactKey}' for crate '{crateName}' was not compiled as a dynamic library crate. " +
                            "Run 'Rils/Clear Build Cache' and rebuild.");
                    }
                    for (int i = 0; i < linkage.Dependencies.Count; i++)
                    {
                        string depName = linkage.Dependencies[i];
                        if (!_loadedCrates.Contains(depName))
                        {
                            LoadCrateRecursive(
                                session,
                                depName,
                                ComputeCrateArtifactKey(depName),
                                entryHint: null,
                                loadingStack);
                        }
                    }
                    session.Instance.LoadModule(module);
                    _loadedCrates.Add(linkage.CrateName);
                    if (!string.Equals(linkage.CrateName, crateName, StringComparison.Ordinal))
                    {
                        _loadedCrates.Add(crateName);
                    }
                }
            }
            finally
            {
                loadingStack.Remove(crateName);
            }
        }

        internal void RegisterBehaviour(RilsBehaviour behaviour)
        {
            if (!_behaviours.Add(behaviour)) return;
            if (behaviour != null && behaviour.gameObject != null)
            {
                int goId = behaviour.gameObject.GetInstanceID();
                _behaviourGameObjectIds[behaviour] = goId;
                if (!_behavioursByGameObjectId.TryGetValue(goId, out List<RilsBehaviour>? list))
                {
                    list = new List<RilsBehaviour>(2);
                    _behavioursByGameObjectId[goId] = list;
                }
                list.Add(behaviour);
            }
        }

        internal void UnregisterBehaviour(RilsBehaviour behaviour)
        {
            _behaviours.Remove(behaviour);
            if (_behaviourGameObjectIds.TryGetValue(behaviour, out int goId))
            {
                _behaviourGameObjectIds.Remove(behaviour);
                if (_behavioursByGameObjectId.TryGetValue(goId, out List<RilsBehaviour>? list))
                {
                    list.Remove(behaviour);
                    if (list.Count == 0)
                    {
                        _behavioursByGameObjectId.Remove(goId);
                    }
                }
            }
        }

        internal bool TryGetBehavioursOnGameObject(int gameObjectInstanceId, out List<RilsBehaviour>? behaviours) =>
            _behavioursByGameObjectId.TryGetValue(gameObjectInstanceId, out behaviours);

        internal void EnsureUpdateManager()
        {
            if (_disposed || _updateManager != null) return;
            _updateManager = RilsUpdateManager.Create(this);
        }

        /// Ticks all active updatable `RilsBehaviour` instances across every loaded crate in
        /// contiguous native batches (called once per frame by `RilsUpdateManager`).
        public void TickUpdates(float deltaTime)
        {
            TickLifecyclePhase(TickPhase.Update, deltaTime);
        }

        public void TickFixedUpdates(float fixedDeltaTime)
        {
            TickLifecyclePhase(TickPhase.FixedUpdate, fixedDeltaTime);
        }

        public void TickLateUpdates(float deltaTime)
        {
            TickLifecyclePhase(TickPhase.LateUpdate, deltaTime);
        }

        private void TickLifecyclePhase(TickPhase phase, float deltaTime)
        {
            if (_disposed || _programList.Count == 0) return;
            global::Unity.Profiling.ProfilerMarker marker = phase switch
            {
                TickPhase.Update => RilsDiagnosticsHub.UpdateBatchMarker,
                TickPhase.FixedUpdate => RilsDiagnosticsHub.FixedUpdateBatchMarker,
                TickPhase.LateUpdate => RilsDiagnosticsHub.LateUpdateBatchMarker,
                _ => RilsDiagnosticsHub.UpdateBatchMarker,
            };
            long startTicks = Stopwatch.GetTimestamp();
            using (marker.Auto())
            {
                RilsValue dtValue = RilsValue.From(deltaTime);
                for (int i = 0; i < _programList.Count && !_disposed; i++)
                {
                    LoadedProgram program = _programList[i];
                    program.TickPhaseBatch(phase, _output, dtValue);
                }
            }
            if (!_disposed && !IsExecutingRils)
            {
                _eventBus.FlushDeferred();
            }
            double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * (1000.0 / Stopwatch.Frequency);
            switch (phase)
            {
                case TickPhase.Update: _lastUpdateMs = elapsedMs; break;
                case TickPhase.FixedUpdate: _lastFixedUpdateMs = elapsedMs; break;
                case TickPhase.LateUpdate: _lastLateUpdateMs = elapsedMs; break;
            }
            RilsDiagnosticsHub.RecordFramePhase((int)phase, elapsedMs, _behaviours.Count, _handles.Count);
        }

        /// Hot-reloads the shared Rils VM session in-place during Play Mode (zero Unity Domain Reload),
        /// capturing every active `RilsBehaviour`'s live serialized field state before teardown and
        /// restoring it onto the freshly compiled `.rilsbc` modules.
        public static RilsHotReloadResult HotReloadInPlace()
        {
            var stopwatch = Stopwatch.StartNew();
            if (_shuttingDown)
            {
                return new RilsHotReloadResult(0, 0, 0, 0, "Runtime is shutting down.");
            }

            RilsUnityRuntime? oldRuntime = _current;
            if (oldRuntime == null || oldRuntime._disposed)
            {
                return new RilsHotReloadResult(0, 0, 0, 0, string.Empty);
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (oldRuntime._dapServer != null && oldRuntime._dapServer.IsPaused)
            {
                return new RilsHotReloadResult(
                    0,
                    0,
                    0,
                    0,
                    "Cannot hot-reload while paused at a debugger breakpoint. Resume execution first.");
            }
#endif

            // Capture EventBus subscriptions (both Rils behaviours and C# managed handlers)
            // BEFORE detaching behaviours from the old runtime.
            RilsEventBusState.HotReloadSnapshot eventBusSnapshot =
                oldRuntime._eventBus.CaptureHotReloadSnapshot();

            var oldSchemaCache = new Dictionary<string, RilsEventTypeSchema?>(StringComparer.Ordinal);
            var liveEntries = new List<(
                RilsBehaviour Behaviour,
                RilsHotReloadNode? SchemaSnapshot,
                Dictionary<string, RilsSerializedFieldValue>? LegacySnapshot)>(oldRuntime._behaviours.Count);

            foreach (RilsBehaviour behaviour in oldRuntime._behaviours)
            {
                if (behaviour == null || behaviour.IsReleased || behaviour.Entry == null) continue;
                RilsHotReloadNode? schemaSnap = behaviour.CaptureSchemaLiveStateSnapshot(oldSchemaCache);
                Dictionary<string, RilsSerializedFieldValue>? legacySnap = schemaSnap == null
                    ? behaviour.CaptureLiveStateSnapshot()
                    : null;
                liveEntries.Add((behaviour, schemaSnap, legacySnap));
            }

            // Detach all active behaviours without triggering OnDestroy before disposing the old VM.
            for (int i = 0; i < liveEntries.Count; i++)
            {
                liveEntries[i].Behaviour.DetachForHotReload();
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // Preserve the live DAP TCP server & attached IDE session across hot-reload.
            RilsDapServer? preservedDap = oldRuntime._dapServer;
            oldRuntime._dapServer = null;
#endif

            _current = null;
            oldRuntime.Dispose();

            int reloaded = 0;
            int preserved = 0;
            int failed = 0;
            string firstError = string.Empty;

            bool needsNewRuntime = liveEntries.Count > 0
                || eventBusSnapshot.HasAnyManagedSubscriptions
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                || preservedDap != null
#endif
                ;

            if (needsNewRuntime)
            {
                RilsUnityRuntime newRuntime;
                try
                {
                    EnsureHooksRegistered();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    newRuntime = new RilsUnityRuntime(explicitHostManifest: null, inheritedDapServer: preservedDap);
                    preservedDap = null;
#else
                    newRuntime = new RilsUnityRuntime(explicitHostManifest: null);
#endif
                    _current = newRuntime;
                }
                catch
                {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    preservedDap?.Dispose();
#endif
                    throw;
                }

                var newSchemaCache = new Dictionary<string, RilsEventTypeSchema?>(StringComparer.Ordinal);
                _hotReloadGeneration++;
                for (int i = 0; i < liveEntries.Count; i++)
                {
                    (RilsBehaviour behaviour, RilsHotReloadNode? schemaSnap, Dictionary<string, RilsSerializedFieldValue>? legacySnap) = liveEntries[i];
                    if (behaviour == null) continue;
                    if (behaviour.ReattachAfterHotReload(newRuntime, schemaSnap, legacySnap, newSchemaCache))
                    {
                        reloaded++;
                        if ((schemaSnap?.Fields != null && schemaSnap.Fields.Count > 0)
                            || (legacySnap != null && legacySnap.Count > 0))
                        {
                            preserved++;
                        }
                    }
                    else
                    {
                        failed++;
                        if (string.IsNullOrEmpty(firstError) && !string.IsNullOrEmpty(behaviour.LastErrorMessage))
                        {
                            firstError = behaviour.LastErrorMessage!;
                        }
                    }
                }

                newRuntime._eventBus.RestoreHotReloadSnapshot(eventBusSnapshot);
            }
            else
            {
                _hotReloadGeneration++;
            }

            stopwatch.Stop();
            return new RilsHotReloadResult(reloaded, preserved, failed, stopwatch.ElapsedMilliseconds, firstError);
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
            _eventBus.Clear();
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
            _behavioursByHandle.Clear();
            _behavioursByGameObjectId.Clear();
            _behaviourGameObjectIds.Clear();
            _activeBehaviourStack.Clear();

            if (_crateSession != null)
            {
                _crateSession.Dispose();
                _crateSession = null;
            }
            _loadedCrates.Clear();

            foreach (LoadedProgram program in _programs.Values)
            {
                program.Dispose();
            }
            _programs.Clear();
            _programList.Clear();

            _output.Flush();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_dapServer != null)
            {
                _dapServer.Dispose();
                _dapServer = null;
            }
#endif
            _runtime.Dispose();
            _hosts.Dispose();
            _handles.Dispose();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            Shutdown();
            RilsDiagnosticsHub.ResetAll();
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
