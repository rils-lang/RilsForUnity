#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    /// Public C# entry point for the strongly-typed cross-crate Rils Event Bus and GameObject Message Bus.
    ///
    /// Events broadcast via `RilsEventBus.Broadcast<T>` / `BroadcastRaw` reach both Rils scripts implementing
    /// `OnEvent<E>` (subscribed via `rils_for_unity::events::subscribe::<E>`) and C# listeners
    /// subscribed via `RilsEventBus.Subscribe<T>` / `SubscribeRaw`.
    /// Targeted messages sent via `RilsEventBus.Send<T>` / `SendRaw` reach all active `OnEvent<E>`
    /// behaviours attached to the target `GameObject` across any crates without requiring `subscribe`.
    public static class RilsEventBus
    {
        public static int PendingDeferredCount =>
            RilsUnityRuntime.Current?.EventBus.PendingDeferredCount ?? 0;

        public static void FlushDeferred() =>
            RilsUnityRuntime.Current?.EventBus.FlushDeferred();

        // --- Tier 1: Zero-recompile dynamic C# <-> Rils typed event API ---

        public static void SubscribeRaw(string eventTypeName, RilsRawEventHandler handler)
        {
            if (string.IsNullOrEmpty(eventTypeName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeTypedRaw(eventTypeName, handler);
        }

        public static void UnsubscribeRaw(string eventTypeName, RilsRawEventHandler handler)
        {
            if (string.IsNullOrEmpty(eventTypeName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeTypedRaw(eventTypeName, handler);
        }

        public static void BroadcastRaw(string eventTypeName, Action<RilsEventBuilder>? configure = null) =>
            RilsUnityRuntime.Current?.EventBus.BroadcastTypedRaw(eventTypeName, configure, forceDeferred: false);

        public static void BroadcastDeferredRaw(string eventTypeName, Action<RilsEventBuilder>? configure = null) =>
            RilsUnityRuntime.Current?.EventBus.BroadcastTypedRaw(eventTypeName, configure, forceDeferred: true);

        public static void SendRaw(GameObject target, string eventTypeName, Action<RilsEventBuilder>? configure = null) =>
            RilsUnityRuntime.Current?.EventBus.SendTypedRaw(target, eventTypeName, configure, forceDeferred: false);

        public static void SendDeferredRaw(GameObject target, string eventTypeName, Action<RilsEventBuilder>? configure = null) =>
            RilsUnityRuntime.Current?.EventBus.SendTypedRaw(target, eventTypeName, configure, forceDeferred: true);

        // --- Tier 2: Strongly-typed `#[unity(event)]` C# <-> Rils API ---

        public static void Subscribe<T>(Action<T> handler) where T : struct, IRilsEvent
        {
            if (handler == null) return;
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeTypedManaged(codec, handler);
        }

        public static void Unsubscribe<T>(Action<T> handler) where T : struct, IRilsEvent
        {
            if (handler == null) return;
            if (!RilsEventCodecRegistry.TryGet<T>(out IRilsEventCodec<T>? codec) || codec == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeTypedManaged(codec, handler);
        }

        public static void Broadcast<T>(in T evt) where T : struct, IRilsEvent
        {
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.Current?.EventBus.BroadcastTypedManaged(codec, in evt, forceDeferred: false);
        }

        public static void BroadcastDeferred<T>(in T evt) where T : struct, IRilsEvent
        {
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.Current?.EventBus.BroadcastTypedManaged(codec, in evt, forceDeferred: true);
        }

        public static void Send<T>(GameObject target, in T evt) where T : struct, IRilsEvent
        {
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.Current?.EventBus.SendTypedManaged(target, codec, in evt, forceDeferred: false);
        }

        public static void SendDeferred<T>(GameObject target, in T evt) where T : struct, IRilsEvent
        {
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.Current?.EventBus.SendTypedManaged(target, codec, in evt, forceDeferred: true);
        }
    }

    internal sealed class RilsEventBusState
    {
        private const int MaxDispatchDepth = 16;
        private const int MaxFlushWaves = 16;

        private struct QueuedEvent
        {
            public bool IsSend;
            public TypedTopicEntry? TypedTopic;
            public string? TypedTypeName;
            public ulong PayloadHandle;
            public RilsInstance? PayloadInstance;
            public GameObject? TargetGo;
        }

        internal interface ITypedManagedGroup
        {
            bool IsEmpty { get; }
            void Dispatch(RilsInstance instance, ulong payloadHandle, UnityObjectHandleTable handles);
        }

        private sealed class TypedManagedGroup<T> : ITypedManagedGroup where T : struct, IRilsEvent
        {
            internal readonly IRilsEventCodec<T> Codec;
            internal readonly List<Action<T>> Handlers = new List<Action<T>>(2);

            internal TypedManagedGroup(IRilsEventCodec<T> codec)
            {
                Codec = codec;
            }

            public bool IsEmpty => Handlers.Count == 0;

            public void Dispatch(RilsInstance instance, ulong payloadHandle, UnityObjectHandleTable handles)
            {
                if (Handlers.Count == 0) return;
                T decoded;
                try
                {
                    decoded = Codec.ReadFrom(instance, payloadHandle, handles);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    return;
                }

                if (Handlers.Count == 1)
                {
                    try { Handlers[0](decoded); }
                    catch (Exception ex) { Debug.LogException(ex); }
                    return;
                }

                Action<T>[] snapshot = Handlers.ToArray();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i](decoded); }
                    catch (Exception ex) { Debug.LogException(ex); }
                }
            }
        }

        internal sealed class TypedTopicEntry
        {
            internal readonly string TypeName;
            internal readonly byte[] Utf8Bytes;
            internal readonly ulong Utf8Hash;
            internal readonly List<RilsBehaviour> RilsSubscribers = new List<RilsBehaviour>(4);
            internal List<RilsRawEventHandler>? RawManagedHandlers;
            internal Dictionary<Type, ITypedManagedGroup>? TypedManagedGroups;

            internal TypedTopicEntry(string typeName, byte[] utf8Bytes, ulong utf8Hash)
            {
                TypeName = typeName;
                Utf8Bytes = utf8Bytes;
                Utf8Hash = utf8Hash;
            }

            internal bool IsEmpty =>
                RilsSubscribers.Count == 0
                && (RawManagedHandlers == null || RawManagedHandlers.Count == 0)
                && (TypedManagedGroups == null || TypedManagedGroups.Count == 0);
        }

        private readonly RilsUnityRuntime _runtime;
        private readonly Dictionary<string, TypedTopicEntry> _typedTopicsByName =
            new Dictionary<string, TypedTopicEntry>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, List<TypedTopicEntry>> _typedTopicsByHash =
            new Dictionary<ulong, List<TypedTopicEntry>>();
        private readonly Dictionary<RilsBehaviour, HashSet<TypedTopicEntry>> _behaviourTypedTopics =
            new Dictionary<RilsBehaviour, HashSet<TypedTopicEntry>>();
        private readonly Dictionary<(RilsInstance Instance, string TypeName), RilsEventTypeSchema> _schemaCache =
            new Dictionary<(RilsInstance Instance, string TypeName), RilsEventTypeSchema>();

        // Depth-indexed reusable snapshot lists eliminate `ToArray()` and closure allocations during dispatch.
        private readonly List<RilsBehaviour>[] _rilsSnapshotPool = new List<RilsBehaviour>[MaxDispatchDepth];
        private readonly List<RilsBehaviour>[] _goScratchPool = new List<RilsBehaviour>[MaxDispatchDepth];
        private int _dispatchDepth;

        // Double-buffered deferred event queue.
        private List<QueuedEvent> _deferredWrite = new List<QueuedEvent>(16);
        private List<QueuedEvent> _deferredRead = new List<QueuedEvent>(16);
        private bool _isFlushing;

        internal int PendingDeferredCount => _deferredWrite.Count;

        internal RilsEventBusState(RilsUnityRuntime runtime)
        {
            _runtime = runtime;
            for (int i = 0; i < MaxDispatchDepth; i++)
            {
                _rilsSnapshotPool[i] = new List<RilsBehaviour>(16);
                _goScratchPool[i] = new List<RilsBehaviour>(4);
            }
        }

        internal void UnsubscribeAllForHost(GameObject host)
        {
            if (host == null) return;
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active != null && ReferenceEquals(active.gameObject, host))
            {
                UnsubscribeBehaviour(active);
                return;
            }

            List<RilsBehaviour> scratch = _goScratchPool[0];
            scratch.Clear();
            host.GetComponents(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (scratch[i] != null) UnsubscribeBehaviour(scratch[i]);
            }
            scratch.Clear();
        }

        internal void UnsubscribeBehaviour(RilsBehaviour behaviour)
        {
            if (behaviour == null) return;
            if (_behaviourTypedTopics.TryGetValue(behaviour, out HashSet<TypedTopicEntry>? typedTopics))
            {
                foreach (TypedTopicEntry topic in typedTopics)
                {
                    topic.RilsSubscribers.Remove(behaviour);
                    PruneTypedTopicIfEmpty(topic);
                }
                _behaviourTypedTopics.Remove(behaviour);
            }
        }

        // --- Strongly-typed `OnEvent<E>` & C# Tier 1 / Tier 2 event bus operations ---

        internal void SubscribeTypedHost(GameObject host, string eventTypeName)
        {
            if (host == null || string.IsNullOrEmpty(eventTypeName)) return;
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active != null && !active.IsReleased && ReferenceEquals(active.gameObject, host))
            {
                SubscribeTypedBehaviour(active, eventTypeName);
                return;
            }

            List<RilsBehaviour> scratch = _goScratchPool[0];
            scratch.Clear();
            host.GetComponents(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                RilsBehaviour b = scratch[i];
                if (b != null
                    && !b.IsReleased
                    && b.EnsureStateCreated()
                    && b.Program != null
                    && b.Entry != null
                    && b.Program.GetOrResolveTypedEventMethod(
                        b.Entry.IsProjectBacked ? b.Entry.CanonicalTypeName : b.Entry.EntryId,
                        eventTypeName).IsValid)
                {
                    SubscribeTypedBehaviour(b, eventTypeName);
                }
            }
            scratch.Clear();
        }

        internal void UnsubscribeTypedHost(GameObject host, string eventTypeName)
        {
            if (host == null || string.IsNullOrEmpty(eventTypeName)) return;
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active != null && ReferenceEquals(active.gameObject, host))
            {
                UnsubscribeTypedBehaviour(active, eventTypeName);
                return;
            }

            List<RilsBehaviour> scratch = _goScratchPool[0];
            scratch.Clear();
            host.GetComponents(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (scratch[i] != null) UnsubscribeTypedBehaviour(scratch[i], eventTypeName);
            }
            scratch.Clear();
        }

        internal void SubscribeTypedBehaviour(RilsBehaviour behaviour, string eventTypeName)
        {
            if (behaviour == null || behaviour.IsReleased || string.IsNullOrEmpty(eventTypeName)) return;
            TypedTopicEntry topic = GetOrCreateTypedTopic(eventTypeName);
            if (!_behaviourTypedTopics.TryGetValue(behaviour, out HashSet<TypedTopicEntry>? topics))
            {
                topics = new HashSet<TypedTopicEntry>();
                _behaviourTypedTopics[behaviour] = topics;
            }
            if (!topics.Add(topic)) return;
            topic.RilsSubscribers.Add(behaviour);
        }

        internal void UnsubscribeTypedBehaviour(RilsBehaviour behaviour, string eventTypeName)
        {
            if (behaviour == null || string.IsNullOrEmpty(eventTypeName)) return;
            if (!_typedTopicsByName.TryGetValue(eventTypeName, out TypedTopicEntry? topic)) return;
            if (_behaviourTypedTopics.TryGetValue(behaviour, out HashSet<TypedTopicEntry>? topics))
            {
                if (!topics.Remove(topic)) return;
                if (topics.Count == 0) _behaviourTypedTopics.Remove(behaviour);
            }
            topic.RilsSubscribers.Remove(behaviour);
            PruneTypedTopicIfEmpty(topic);
        }

        internal void SubscribeTypedRaw(string eventTypeName, RilsRawEventHandler handler)
        {
            TypedTopicEntry topic = GetOrCreateTypedTopic(eventTypeName);
            if (topic.RawManagedHandlers == null) topic.RawManagedHandlers = new List<RilsRawEventHandler>(2);
            if (!topic.RawManagedHandlers.Contains(handler)) topic.RawManagedHandlers.Add(handler);
        }

        internal void UnsubscribeTypedRaw(string eventTypeName, RilsRawEventHandler handler)
        {
            if (!_typedTopicsByName.TryGetValue(eventTypeName, out TypedTopicEntry? topic)) return;
            if (topic.RawManagedHandlers != null)
            {
                topic.RawManagedHandlers.Remove(handler);
                PruneTypedTopicIfEmpty(topic);
            }
        }

        internal void SubscribeTypedManaged<T>(IRilsEventCodec<T> codec, Action<T> handler) where T : struct, IRilsEvent
        {
            TypedTopicEntry topic = GetOrCreateTypedTopic(codec.RilsTypeName);
            if (topic.TypedManagedGroups == null)
            {
                topic.TypedManagedGroups = new Dictionary<Type, ITypedManagedGroup>(1);
            }
            if (!topic.TypedManagedGroups.TryGetValue(typeof(T), out ITypedManagedGroup? existing))
            {
                var created = new TypedManagedGroup<T>(codec);
                topic.TypedManagedGroups[typeof(T)] = created;
                created.Handlers.Add(handler);
                return;
            }
            var group = (TypedManagedGroup<T>)existing;
            if (!group.Handlers.Contains(handler)) group.Handlers.Add(handler);
        }

        internal void UnsubscribeTypedManaged<T>(IRilsEventCodec<T> codec, Action<T> handler) where T : struct, IRilsEvent
        {
            if (!_typedTopicsByName.TryGetValue(codec.RilsTypeName, out TypedTopicEntry? topic)) return;
            if (topic.TypedManagedGroups == null
                || !topic.TypedManagedGroups.TryGetValue(typeof(T), out ITypedManagedGroup? existing))
            {
                return;
            }
            var group = (TypedManagedGroup<T>)existing;
            group.Handlers.Remove(handler);
            if (group.IsEmpty)
            {
                topic.TypedManagedGroups.Remove(typeof(T));
                PruneTypedTopicIfEmpty(topic);
            }
        }

        internal void BroadcastTypedFromRils(RilsRawValue rawTypeName, ulong payloadHandle)
        {
            if (payloadHandle == 0) return;
            RilsInstance? instance = _runtime.ActiveBehaviour?.Program?.Instance
                ?? _runtime.ResolveEventInstance();
            if (!TryLookupTypedTopicRaw(rawTypeName, out TypedTopicEntry? topic) || topic == null || topic.IsEmpty)
            {
                instance?.DestroyScriptValueHandle(payloadHandle);
                return;
            }
            if (instance == null || instance.IsDisposed)
            {
                return;
            }
            if (_runtime.IsExecutingRils)
            {
                _deferredWrite.Add(new QueuedEvent
                {
                    IsSend = false,
                    TypedTopic = topic,
                    TypedTypeName = topic.TypeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToTopicAndDestroy(topic, instance, payloadHandle);
        }

        internal void SendTypedFromRils(GameObject target, RilsRawValue rawTypeName, ulong payloadHandle)
        {
            if (payloadHandle == 0) return;
            RilsInstance? instance = _runtime.ActiveBehaviour?.Program?.Instance
                ?? _runtime.ResolveEventInstance();
            if (target == null || instance == null || instance.IsDisposed)
            {
                instance?.DestroyScriptValueHandle(payloadHandle);
                return;
            }
            string typeName = TryLookupTypedTopicRaw(rawTypeName, out TypedTopicEntry? existing) && existing != null
                ? existing.TypeName
                : rawTypeName.AsStrRef();
            if (_runtime.IsExecutingRils)
            {
                _deferredWrite.Add(new QueuedEvent
                {
                    IsSend = true,
                    TargetGo = target,
                    TypedTypeName = typeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToGameObjectAndDestroy(target, typeName, instance, payloadHandle);
        }

        internal void BroadcastTypedRaw(string eventTypeName, Action<RilsEventBuilder>? configure, bool forceDeferred)
        {
            if (string.IsNullOrEmpty(eventTypeName)) return;
            if (!_typedTopicsByName.TryGetValue(eventTypeName, out TypedTopicEntry? topic) || topic.IsEmpty)
            {
                return;
            }
            RilsInstance? instance = _runtime.ResolveEventInstance(eventTypeName);
            if (instance == null || instance.IsDisposed) return;

            ulong payloadHandle = BuildRawTypedPayload(instance, eventTypeName, configure);
            if (payloadHandle == 0) return;
            if (forceDeferred || _runtime.IsExecutingRils)
            {
                _deferredWrite.Add(new QueuedEvent
                {
                    IsSend = false,
                    TypedTopic = topic,
                    TypedTypeName = eventTypeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToTopicAndDestroy(topic, instance, payloadHandle);
        }

        internal void SendTypedRaw(GameObject target, string eventTypeName, Action<RilsEventBuilder>? configure, bool forceDeferred)
        {
            if (target == null || string.IsNullOrEmpty(eventTypeName)) return;
            RilsInstance? instance = _runtime.ResolveEventInstance(eventTypeName);
            if (instance == null || instance.IsDisposed) return;

            ulong payloadHandle = BuildRawTypedPayload(instance, eventTypeName, configure);
            if (payloadHandle == 0) return;
            if (forceDeferred || _runtime.IsExecutingRils)
            {
                _deferredWrite.Add(new QueuedEvent
                {
                    IsSend = true,
                    TargetGo = target,
                    TypedTypeName = eventTypeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToGameObjectAndDestroy(target, eventTypeName, instance, payloadHandle);
        }

        internal void BroadcastTypedManaged<T>(IRilsEventCodec<T> codec, in T evt, bool forceDeferred) where T : struct, IRilsEvent
        {
            string eventTypeName = codec.RilsTypeName;
            if (!_typedTopicsByName.TryGetValue(eventTypeName, out TypedTopicEntry? topic) || topic.IsEmpty)
            {
                return;
            }
            RilsInstance? instance = _runtime.ResolveEventInstance(eventTypeName);
            if (instance == null || instance.IsDisposed) return;

            ulong payloadHandle = codec.WriteTo(instance, in evt, _runtime.Handles);
            if (payloadHandle == 0) return;
            if (forceDeferred || _runtime.IsExecutingRils)
            {
                _deferredWrite.Add(new QueuedEvent
                {
                    IsSend = false,
                    TypedTopic = topic,
                    TypedTypeName = eventTypeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToTopicAndDestroy(topic, instance, payloadHandle);
        }

        internal void SendTypedManaged<T>(GameObject target, IRilsEventCodec<T> codec, in T evt, bool forceDeferred) where T : struct, IRilsEvent
        {
            if (target == null) return;
            string eventTypeName = codec.RilsTypeName;
            RilsInstance? instance = _runtime.ResolveEventInstance(eventTypeName);
            if (instance == null || instance.IsDisposed) return;

            ulong payloadHandle = codec.WriteTo(instance, in evt, _runtime.Handles);
            if (payloadHandle == 0) return;
            if (forceDeferred || _runtime.IsExecutingRils)
            {
                _deferredWrite.Add(new QueuedEvent
                {
                    IsSend = true,
                    TargetGo = target,
                    TypedTypeName = eventTypeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToGameObjectAndDestroy(target, eventTypeName, instance, payloadHandle);
        }

        private ulong BuildRawTypedPayload(RilsInstance instance, string eventTypeName, Action<RilsEventBuilder>? configure)
        {
            RilsEventTypeSchema schema = GetOrParseTypeSchema(instance, eventTypeName);
            var overrides = new List<RilsFieldPathOverride>(4);
            if (configure != null)
            {
                var builder = new RilsEventBuilder(
                    schema,
                    schema.RootStruct,
                    schema.RootEnum,
                    _runtime.Handles,
                    Array.Empty<RilsPathSegment>(),
                    overrides);
                configure(builder);
            }
            return instance.CreateRawValueWithPathOverrides(eventTypeName, overrides);
        }

        private RilsEventTypeSchema GetOrParseTypeSchema(RilsInstance instance, string eventTypeName)
        {
            var key = (instance, eventTypeName);
            if (_schemaCache.TryGetValue(key, out RilsEventTypeSchema? cached))
            {
                return cached;
            }
            if (!instance.TryGetTypeFieldsJson(eventTypeName, out string json) || string.IsNullOrEmpty(json))
            {
                throw new InvalidOperationException(
                    $"Rils event type '{eventTypeName}' was not found in the active Rils instance.");
            }
            RilsEventTypeSchema parsed = RilsEventTypeSchema.Parse(json);
            _schemaCache[key] = parsed;
            return parsed;
        }

        private void DispatchTypedToTopicAndDestroy(TypedTopicEntry topic, RilsInstance instance, ulong payloadHandle)
        {
            try
            {
                if (instance.IsDisposed || topic.IsEmpty) return;
                if (!TryEnterDispatch(topic.TypeName)) return;
                bool trace = RilsDiagnosticsHub.ShouldRecordEvents;
                long traceStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                string senderName = trace ? FormatSenderName() : string.Empty;
                int receiverCount = 0;
                try
                {
                    // 1. Dispatch zero-copy `&E` to all subscribed Rils `OnEvent<E>` behaviours.
                    List<RilsBehaviour> list = topic.RilsSubscribers;
                    int count = list.Count;
                    if (count > 0)
                    {
                        List<RilsBehaviour> snapshot = _rilsSnapshotPool[_dispatchDepth - 1];
                        snapshot.Clear();
                        for (int i = 0; i < count; i++) snapshot.Add(list[i]);
                        try
                        {
                            for (int i = 0; i < snapshot.Count; i++)
                            {
                                RilsBehaviour b = snapshot[i];
                                if (b == null || b.IsReleased || !b.isActiveAndEnabled || !b.HasLiveState) continue;
                                if (InvokeBehaviourTypedEvent(b, topic.TypeName, payloadHandle))
                                {
                                    receiverCount++;
                                }
                            }
                        }
                        finally { snapshot.Clear(); }
                    }

                    // 2. Dispatch Tier 1 zero-alloc `RilsEventView` to C# `SubscribeRaw` handlers.
                    if (topic.RawManagedHandlers != null && topic.RawManagedHandlers.Count > 0)
                    {
                        RilsEventTypeSchema schema = GetOrParseTypeSchema(instance, topic.TypeName);
                        var view = new RilsEventView(
                            instance,
                            payloadHandle,
                            _runtime.Handles,
                            schema,
                            schema.RootStruct,
                            schema.RootEnum,
                            Array.Empty<RilsPathSegment>());
                        if (topic.RawManagedHandlers.Count == 1)
                        {
                            receiverCount++;
                            try { topic.RawManagedHandlers[0](in view); }
                            catch (Exception ex) { Debug.LogException(ex); }
                        }
                        else
                        {
                            RilsRawEventHandler[] snapshot = topic.RawManagedHandlers.ToArray();
                            receiverCount += snapshot.Length;
                            for (int i = 0; i < snapshot.Length; i++)
                            {
                                try { snapshot[i](in view); }
                                catch (Exception ex) { Debug.LogException(ex); }
                            }
                        }
                    }

                    // 3. Dispatch Tier 2 strongly-typed `Subscribe<T>` handlers (decoded once per T).
                    if (topic.TypedManagedGroups != null && topic.TypedManagedGroups.Count > 0)
                    {
                        if (topic.TypedManagedGroups.Count == 1)
                        {
                            foreach (ITypedManagedGroup group in topic.TypedManagedGroups.Values)
                            {
                                receiverCount++;
                                group.Dispatch(instance, payloadHandle, _runtime.Handles);
                            }
                        }
                        else
                        {
                            var groups = new List<ITypedManagedGroup>(topic.TypedManagedGroups.Values);
                            receiverCount += groups.Count;
                            for (int i = 0; i < groups.Count; i++)
                            {
                                groups[i].Dispatch(instance, payloadHandle, _runtime.Handles);
                            }
                        }
                    }
                }
                finally
                {
                    if (trace)
                    {
                        double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - traceStart)
                            * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                        RilsDiagnosticsHub.RecordEventTrace(
                            RilsEventTraceMode.BroadcastTyped,
                            _isFlushing,
                            topic.TypeName,
                            string.Empty,
                            senderName,
                            FormatTypedPayloadSummary(instance, topic.TypeName, payloadHandle),
                            receiverCount,
                            elapsedMs);
                    }
                    _dispatchDepth--;
                }
            }
            finally
            {
                instance.DestroyScriptValueHandle(payloadHandle);
            }
        }

        private void DispatchTypedToGameObjectAndDestroy(
            GameObject target,
            string eventTypeName,
            RilsInstance instance,
            ulong payloadHandle)
        {
            try
            {
                if (target == null || instance.IsDisposed) return;
                if (!TryEnterDispatch(eventTypeName)) return;
                bool trace = RilsDiagnosticsHub.ShouldRecordEvents;
                long traceStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                string senderName = trace ? FormatSenderName() : string.Empty;
                string targetName = trace ? target.name : string.Empty;
                int receiverCount = 0;
                try
                {
                    int goId = target.GetInstanceID();
                    if (_runtime.TryGetBehavioursOnGameObject(goId, out List<RilsBehaviour>? indexed)
                        && indexed != null
                        && indexed.Count > 0)
                    {
                        if (indexed.Count == 1)
                        {
                            RilsBehaviour b = indexed[0];
                            if (b != null && !b.IsReleased && b.isActiveAndEnabled && b.EnsureStateCreated())
                            {
                                if (InvokeBehaviourTypedEvent(b, eventTypeName, payloadHandle))
                                {
                                    receiverCount++;
                                }
                            }
                            return;
                        }

                        List<RilsBehaviour> snapshot = _rilsSnapshotPool[_dispatchDepth - 1];
                        snapshot.Clear();
                        for (int i = 0; i < indexed.Count; i++) snapshot.Add(indexed[i]);
                        try
                        {
                            for (int i = 0; i < snapshot.Count; i++)
                            {
                                RilsBehaviour b = snapshot[i];
                                if (b != null && !b.IsReleased && b.isActiveAndEnabled && b.EnsureStateCreated())
                                {
                                    if (InvokeBehaviourTypedEvent(b, eventTypeName, payloadHandle))
                                    {
                                        receiverCount++;
                                    }
                                }
                            }
                        }
                        finally { snapshot.Clear(); }
                        return;
                    }

                    List<RilsBehaviour> scratch = _goScratchPool[_dispatchDepth - 1];
                    scratch.Clear();
                    target.GetComponents(scratch);
                    try
                    {
                        for (int i = 0; i < scratch.Count; i++)
                        {
                            RilsBehaviour b = scratch[i];
                            if (b == null || b.IsReleased || !b.isActiveAndEnabled) continue;
                            if (!b.EnsureStateCreated()) continue;
                            if (InvokeBehaviourTypedEvent(b, eventTypeName, payloadHandle))
                            {
                                receiverCount++;
                            }
                        }
                    }
                    finally { scratch.Clear(); }
                }
                finally
                {
                    if (trace)
                    {
                        double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - traceStart)
                            * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                        RilsDiagnosticsHub.RecordEventTrace(
                            RilsEventTraceMode.SendTyped,
                            _isFlushing,
                            eventTypeName,
                            targetName,
                            senderName,
                            FormatTypedPayloadSummary(instance, eventTypeName, payloadHandle),
                            receiverCount,
                            elapsedMs);
                    }
                    _dispatchDepth--;
                }
            }
            finally
            {
                instance.DestroyScriptValueHandle(payloadHandle);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool InvokeBehaviourTypedEvent(RilsBehaviour b, string eventTypeName, ulong payloadHandle)
        {
            RilsUnityRuntime.LoadedProgram? program = b.Program;
            RilsScriptValue? state = b.State;
            RilsEntryAsset? entry = b.Entry;
            if (program == null || state == null || entry == null) return false;

            string runtimeTypeName = entry.IsProjectBacked ? entry.CanonicalTypeName : entry.EntryId;
            RilsTraitMethodHandle method = program.GetOrResolveTypedEventMethod(runtimeTypeName, eventTypeName);
            if (!method.IsValid) return false;

            program.InvokeTypedEvent(
                _runtime.Output,
                _runtime,
                b,
                state,
                method,
                b.SelfValue,
                payloadHandle,
                eventTypeName);
            return true;
        }

        /// Drains all queued deferred events in FIFO waves once no Rils hook holds `&mut self`.
        internal void FlushDeferred()
        {
            if (_isFlushing || _deferredWrite.Count == 0 || _runtime.IsExecutingRils)
            {
                return;
            }

            _isFlushing = true;
            long flushStart = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using (RilsDiagnosticsHub.EventFlushMarker.Auto())
                {
                    int wave = 0;
                    while (_deferredWrite.Count > 0)
                    {
                        if (++wave > MaxFlushWaves)
                        {
                            Debug.LogError(
                                $"RilsEventBus exceeded maximum deferred flush waves ({MaxFlushWaves}); " +
                                $"dropping {_deferredWrite.Count} queued event(s) to prevent infinite event loops.");
                            ReleaseQueuedTypedPayloads(_deferredWrite);
                            _deferredWrite.Clear();
                            break;
                        }

                        // Swap front/back double buffers so cascading events emitted during this wave queue cleanly.
                        (_deferredWrite, _deferredRead) = (_deferredRead, _deferredWrite);
                        _deferredWrite.Clear();

                        int count = _deferredRead.Count;
                        for (int i = 0; i < count; i++)
                        {
                            DispatchQueuedEvent(_deferredRead[i]);
                        }

                        _deferredRead.Clear();
                    }
                }
            }
            finally
            {
                double flushMs = (System.Diagnostics.Stopwatch.GetTimestamp() - flushStart)
                    * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                RilsDiagnosticsHub.RecordEventFlush(flushMs);
                _isFlushing = false;
            }
        }

        private void DispatchQueuedEvent(in QueuedEvent ev)
        {
            if (ev.PayloadHandle == 0) return;
            RilsInstance? instance = ev.PayloadInstance;
            if (instance == null || instance.IsDisposed) return;
            if (ev.IsSend)
            {
                if (ev.TargetGo != null)
                {
                    DispatchTypedToGameObjectAndDestroy(
                        ev.TargetGo,
                        ev.TypedTypeName ?? string.Empty,
                        instance,
                        ev.PayloadHandle);
                }
                else
                {
                    instance.DestroyScriptValueHandle(ev.PayloadHandle);
                }
            }
            else if (ev.TypedTopic != null)
            {
                DispatchTypedToTopicAndDestroy(ev.TypedTopic, instance, ev.PayloadHandle);
            }
            else
            {
                instance.DestroyScriptValueHandle(ev.PayloadHandle);
            }
        }

        private static void ReleaseQueuedTypedPayloads(List<QueuedEvent> queue)
        {
            for (int i = 0; i < queue.Count; i++)
            {
                QueuedEvent ev = queue[i];
                if (ev.PayloadHandle != 0 && ev.PayloadInstance != null && !ev.PayloadInstance.IsDisposed)
                {
                    ev.PayloadInstance.DestroyScriptValueHandle(ev.PayloadHandle);
                }
            }
        }

        internal sealed class HotReloadSnapshot
        {
            internal sealed class TypedTopicSnapshot
            {
                internal readonly string TypeName;
                internal readonly List<RilsBehaviour> RilsSubscribers;
                internal readonly List<RilsRawEventHandler>? RawManagedHandlers;
                internal readonly Dictionary<Type, ITypedManagedGroup>? TypedManagedGroups;

                internal TypedTopicSnapshot(TypedTopicEntry entry)
                {
                    TypeName = entry.TypeName;
                    RilsSubscribers = new List<RilsBehaviour>(entry.RilsSubscribers);
                    RawManagedHandlers = entry.RawManagedHandlers != null
                        ? new List<RilsRawEventHandler>(entry.RawManagedHandlers)
                        : null;
                    TypedManagedGroups = entry.TypedManagedGroups != null
                        ? new Dictionary<Type, ITypedManagedGroup>(entry.TypedManagedGroups)
                        : null;
                }

                internal bool HasManagedHandlers =>
                    (RawManagedHandlers != null && RawManagedHandlers.Count > 0)
                    || (TypedManagedGroups != null && TypedManagedGroups.Count > 0);
            }

            internal readonly List<TypedTopicSnapshot> TypedTopics = new List<TypedTopicSnapshot>();

            internal bool HasAnyManagedSubscriptions
            {
                get
                {
                    for (int i = 0; i < TypedTopics.Count; i++)
                        if (TypedTopics[i].HasManagedHandlers) return true;
                    return false;
                }
            }
        }

        internal HotReloadSnapshot CaptureHotReloadSnapshot()
        {
            var snapshot = new HotReloadSnapshot();
            foreach (TypedTopicEntry entry in _typedTopicsByName.Values)
            {
                if (!entry.IsEmpty)
                {
                    snapshot.TypedTopics.Add(new HotReloadSnapshot.TypedTopicSnapshot(entry));
                }
            }
            return snapshot;
        }

        internal void RestoreHotReloadSnapshot(HotReloadSnapshot? snapshot)
        {
            if (snapshot == null) return;

            for (int i = 0; i < snapshot.TypedTopics.Count; i++)
            {
                HotReloadSnapshot.TypedTopicSnapshot saved = snapshot.TypedTopics[i];
                if (saved.HasManagedHandlers)
                {
                    TypedTopicEntry topic = GetOrCreateTypedTopic(saved.TypeName);
                    if (saved.RawManagedHandlers != null && saved.RawManagedHandlers.Count > 0)
                        (topic.RawManagedHandlers ??= new List<RilsRawEventHandler>()).AddRange(saved.RawManagedHandlers);
                    if (saved.TypedManagedGroups != null && saved.TypedManagedGroups.Count > 0)
                    {
                        topic.TypedManagedGroups ??= new Dictionary<Type, ITypedManagedGroup>();
                        foreach (KeyValuePair<Type, ITypedManagedGroup> kv in saved.TypedManagedGroups)
                        {
                            topic.TypedManagedGroups[kv.Key] = kv.Value;
                        }
                    }
                }

                for (int j = 0; j < saved.RilsSubscribers.Count; j++)
                {
                    RilsBehaviour b = saved.RilsSubscribers[j];
                    if (b == null || b.IsReleased || !b.HasLiveState || b.Program == null || b.Entry == null)
                    {
                        continue;
                    }
                    string runtimeTypeName = b.Entry.IsProjectBacked ? b.Entry.CanonicalTypeName : b.Entry.EntryId;
                    if (b.Program.GetOrResolveTypedEventMethod(runtimeTypeName, saved.TypeName).IsValid)
                    {
                        SubscribeTypedBehaviour(b, saved.TypeName);
                    }
                }
            }
        }

        internal void Clear()
        {
            ReleaseQueuedTypedPayloads(_deferredWrite);
            ReleaseQueuedTypedPayloads(_deferredRead);
            _typedTopicsByName.Clear();
            _typedTopicsByHash.Clear();
            _behaviourTypedTopics.Clear();
            _schemaCache.Clear();
            for (int i = 0; i < MaxDispatchDepth; i++)
            {
                _rilsSnapshotPool[i].Clear();
                _goScratchPool[i].Clear();
            }
            _dispatchDepth = 0;
            _deferredWrite.Clear();
            _deferredRead.Clear();
            _isFlushing = false;
        }

        private bool TryEnterDispatch(string eventName)
        {
            if (_dispatchDepth >= MaxDispatchDepth)
            {
                Debug.LogError(
                    $"RilsEventBus exceeded maximum re-entrant dispatch depth ({MaxDispatchDepth}) while dispatching '{eventName}'.");
                return false;
            }
            _dispatchDepth++;
            return true;
        }

        internal void CaptureSubscriptions(List<RilsEventSubscriptionInfo> output)
        {
            foreach (KeyValuePair<string, TypedTopicEntry> pair in _typedTopicsByName)
            {
                TypedTopicEntry topic = pair.Value;
                if (topic.IsEmpty) continue;
                int managedCount = (topic.RawManagedHandlers?.Count ?? 0) + (topic.TypedManagedGroups?.Count ?? 0);
                var labels = new List<string>(topic.RilsSubscribers.Count + managedCount);
                for (int i = 0; i < topic.RilsSubscribers.Count; i++)
                {
                    RilsBehaviour b = topic.RilsSubscribers[i];
                    if (b == null) continue;
                    string entry = b.Entry != null ? b.Entry.EntryId : "?";
                    labels.Add($"{b.name} ({entry})");
                }
                if (topic.RawManagedHandlers != null && topic.RawManagedHandlers.Count > 0)
                {
                    labels.Add($"C# Raw x{topic.RawManagedHandlers.Count}");
                }
                if (topic.TypedManagedGroups != null && topic.TypedManagedGroups.Count > 0)
                {
                    labels.Add($"C# Typed x{topic.TypedManagedGroups.Count}");
                }
                output.Add(new RilsEventSubscriptionInfo(
                    topic.TypeName,
                    isTyped: true,
                    topic.RilsSubscribers.Count,
                    managedCount,
                    labels.ToArray()));
            }

            output.Sort((a, b) => string.Compare(a.EventName, b.EventName, StringComparison.Ordinal));
        }

        private string FormatSenderName()
        {
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active == null) return "C#";
            string entry = active.Entry != null ? active.Entry.EntryId : string.Empty;
            return string.IsNullOrEmpty(entry) ? active.name : $"{active.name} ({entry})";
        }

        private string FormatTypedPayloadSummary(RilsInstance instance, string eventTypeName, ulong payloadHandle)
        {
            try
            {
                RilsEventTypeSchema schema = GetOrParseTypeSchema(instance, eventTypeName);
                if (schema.RootStruct != null && schema.RootStruct.Fields != null)
                {
                    int fieldCount = schema.RootStruct.Fields.Length;
                    int previewCount = Math.Min(fieldCount, 4);
                    var sb = new StringBuilder(64);
                    sb.Append("{ ");
                    for (int i = 0; i < previewCount; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        RilsEventTypeSchema.FieldInfo f = schema.RootStruct.Fields[i];
                        sb.Append(f.Name).Append(": ");
                        RilsValue val = instance.GetPathByHandle(
                            payloadHandle,
                            stackalloc RilsPathSegment[] { RilsPathSegment.Field((uint)i) },
                            out RilsFieldPathValueKind vkind,
                            out uint variantTag,
                            out int vecLen);
                        sb.Append(FormatPathPreviewValue(f, vkind, variantTag, vecLen, val));
                    }
                    if (fieldCount > previewCount) sb.Append(", ...");
                    sb.Append(" }");
                    return sb.ToString();
                }
                if (schema.RootEnum != null && schema.RootEnum.Variants != null)
                {
                    instance.GetPathByHandle(
                        payloadHandle,
                        ReadOnlySpan<RilsPathSegment>.Empty,
                        out RilsFieldPathValueKind vkind,
                        out uint variantTag,
                        out _);
                    if ((vkind == RilsFieldPathValueKind.EnumVariant || vkind == RilsFieldPathValueKind.OptionSomeEnum)
                        && variantTag < (uint)schema.RootEnum.Variants.Length)
                    {
                        return schema.RootEnum.Variants[variantTag].Name;
                    }
                }
            }
            catch
            {
                // Best-effort diagnostics preview; never fail dispatch.
            }
            return eventTypeName;
        }

        private string FormatPathPreviewValue(
            RilsEventTypeSchema.FieldInfo field,
            RilsFieldPathValueKind vkind,
            uint variantTag,
            int vecLen,
            RilsValue val)
        {
            if (vkind == RilsFieldPathValueKind.OptionNone) return "None";
            if (vkind == RilsFieldPathValueKind.VecLen) return $"[{vecLen}]";
            if (vkind == RilsFieldPathValueKind.EnumVariant || vkind == RilsFieldPathValueKind.OptionSomeEnum)
            {
                return $"#{variantTag}";
            }
            switch (val.Tag)
            {
                case RilsValueTag.Bool: return val.AsBool() ? "true" : "false";
                case RilsValueTag.I8: return val.AsI8().ToString();
                case RilsValueTag.I16: return val.AsI16().ToString();
                case RilsValueTag.I32: return val.AsI32().ToString();
                case RilsValueTag.I64: return val.AsI64().ToString();
                case RilsValueTag.U8: return val.AsU8().ToString();
                case RilsValueTag.U16: return val.AsU16().ToString();
                case RilsValueTag.U32: return val.AsU32().ToString();
                case RilsValueTag.U64: return val.AsU64().ToString();
                case RilsValueTag.F32: return val.AsF32().ToString("G5");
                case RilsValueTag.F64: return val.AsF64().ToString("G5");
                case RilsValueTag.String:
                    string s = val.AsString();
                    return s.Length > 24 ? $"\"{s.Substring(0, 24)}...\"" : $"\"{s}\"";
                case RilsValueTag.HostHandle:
                    if (_runtime.Handles.TryResolve(val.AsHostHandle(_runtime.Handles.SessionId), out UnityEngine.Object? obj) && obj != null)
                    {
                        return obj.name;
                    }
                    return "<destroyed>";
                case RilsValueTag.InlineValue:
                    return field.RilsType;
                default:
                    return "...";
            }
        }

        private TypedTopicEntry GetOrCreateTypedTopic(string eventTypeName)
        {
            if (_typedTopicsByName.TryGetValue(eventTypeName, out TypedTopicEntry? existing))
            {
                return existing;
            }
            byte[] utf8 = Encoding.UTF8.GetBytes(eventTypeName);
            ulong hash = HashUtf8(utf8);
            var created = new TypedTopicEntry(eventTypeName, utf8, hash);
            _typedTopicsByName[eventTypeName] = created;
            if (!_typedTopicsByHash.TryGetValue(hash, out List<TypedTopicEntry>? bucket))
            {
                bucket = new List<TypedTopicEntry>(1);
                _typedTopicsByHash[hash] = bucket;
            }
            bucket.Add(created);
            return created;
        }

        private void PruneTypedTopicIfEmpty(TypedTopicEntry topic)
        {
            if (!topic.IsEmpty) return;
            _typedTopicsByName.Remove(topic.TypeName);
            if (_typedTopicsByHash.TryGetValue(topic.Utf8Hash, out List<TypedTopicEntry>? bucket))
            {
                bucket.Remove(topic);
                if (bucket.Count == 0) _typedTopicsByHash.Remove(topic.Utf8Hash);
            }
        }

        private unsafe bool TryLookupTypedTopicRaw(RilsRawValue rawTypeName, out TypedTopicEntry? topic)
        {
            if (_typedTopicsByHash.Count == 0)
            {
                topic = null;
                return false;
            }
            if (rawTypeName.IsBorrowedStrRef)
            {
                int len = checked((int)rawTypeName.High);
                if (len == 0)
                {
                    topic = null;
                    return false;
                }
                byte* ptr = (byte*)rawTypeName.Low;
                ulong hash = HashUtf8Ptr(ptr, len);
                if (_typedTopicsByHash.TryGetValue(hash, out List<TypedTopicEntry>? bucket))
                {
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        TypedTopicEntry candidate = bucket[i];
                        if (Utf8Equals(candidate.Utf8Bytes, ptr, len))
                        {
                            topic = candidate;
                            return true;
                        }
                    }
                }
                topic = null;
                return false;
            }
            string fallback = rawTypeName.AsStrRef();
            return _typedTopicsByName.TryGetValue(fallback, out topic);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong HashUtf8(byte[] bytes)
        {
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe ulong HashUtf8Ptr(byte* ptr, int len)
        {
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < len; i++)
            {
                hash ^= ptr[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe bool Utf8Equals(byte[] expected, byte* ptr, int len)
        {
            if (expected.Length != len) return false;
            for (int i = 0; i < len; i++)
            {
                if (expected[i] != ptr[i]) return false;
            }
            return true;
        }
    }
}
