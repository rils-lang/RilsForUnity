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
    /// Public C# entry point for the cross-crate Rils Event Bus and GameObject Message Bus.
    ///
    /// Events emitted via `RilsEventBus.Emit*` reach both Rils scripts subscribed via
    /// `rils_for_unity::events::subscribe` and C# listeners subscribed via `RilsEventBus.Subscribe*`.
    /// Targeted messages sent via `RilsEventBus.Send*` reach all active `RilsEventReceiver`
    /// behaviours attached to the target `GameObject` across any crates without requiring `subscribe`.
    public static class RilsEventBus
    {
        public static void Subscribe(string eventName, Action handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManaged(eventName, handler);
        }

        public static void Unsubscribe(string eventName, Action handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManaged(eventName, handler);
        }

        public static void SubscribeI32(string eventName, Action<int> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManagedI32(eventName, handler);
        }

        public static void UnsubscribeI32(string eventName, Action<int> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManagedI32(eventName, handler);
        }

        public static void SubscribeF32(string eventName, Action<float> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManagedF32(eventName, handler);
        }

        public static void UnsubscribeF32(string eventName, Action<float> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManagedF32(eventName, handler);
        }

        public static void SubscribeBool(string eventName, Action<bool> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManagedBool(eventName, handler);
        }

        public static void UnsubscribeBool(string eventName, Action<bool> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManagedBool(eventName, handler);
        }

        public static void SubscribeStr(string eventName, Action<string> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManagedStr(eventName, handler);
        }

        public static void UnsubscribeStr(string eventName, Action<string> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManagedStr(eventName, handler);
        }

        public static void SubscribeVec3(string eventName, Action<Vector3> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManagedVec3(eventName, handler);
        }

        public static void UnsubscribeVec3(string eventName, Action<Vector3> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManagedVec3(eventName, handler);
        }

        public static void SubscribeObject(string eventName, Action<GameObject> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.GetOrCreate().EventBus.SubscribeManagedObject(eventName, handler);
        }

        public static void UnsubscribeObject(string eventName, Action<GameObject> handler)
        {
            if (string.IsNullOrEmpty(eventName) || handler == null) return;
            RilsUnityRuntime.Current?.EventBus.UnsubscribeManagedObject(eventName, handler);
        }

        public static void Emit(string eventName) =>
            RilsUnityRuntime.Current?.EventBus.Emit(eventName);

        public static void EmitI32(string eventName, int value) =>
            RilsUnityRuntime.Current?.EventBus.EmitI32(eventName, value);

        public static void EmitF32(string eventName, float value) =>
            RilsUnityRuntime.Current?.EventBus.EmitF32(eventName, value);

        public static void EmitBool(string eventName, bool value) =>
            RilsUnityRuntime.Current?.EventBus.EmitBool(eventName, value);

        public static void EmitStr(string eventName, string value) =>
            RilsUnityRuntime.Current?.EventBus.EmitStr(eventName, value ?? string.Empty);

        public static void EmitVec3(string eventName, Vector3 value) =>
            RilsUnityRuntime.Current?.EventBus.EmitVec3(eventName, value);

        public static void EmitObject(string eventName, GameObject value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            RilsUnityRuntime.Current?.EventBus.EmitObject(eventName, value);
        }

        public static void Send(GameObject target, string eventName) =>
            RilsUnityRuntime.Current?.EventBus.Send(target, eventName);

        public static void SendI32(GameObject target, string eventName, int value) =>
            RilsUnityRuntime.Current?.EventBus.SendI32(target, eventName, value);

        public static void SendF32(GameObject target, string eventName, float value) =>
            RilsUnityRuntime.Current?.EventBus.SendF32(target, eventName, value);

        public static void SendBool(GameObject target, string eventName, bool value) =>
            RilsUnityRuntime.Current?.EventBus.SendBool(target, eventName, value);

        public static void SendStr(GameObject target, string eventName, string value) =>
            RilsUnityRuntime.Current?.EventBus.SendStr(target, eventName, value ?? string.Empty);

        public static void SendVec3(GameObject target, string eventName, Vector3 value) =>
            RilsUnityRuntime.Current?.EventBus.SendVec3(target, eventName, value);

        public static void SendObject(GameObject target, string eventName, GameObject value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            RilsUnityRuntime.Current?.EventBus.SendObject(target, eventName, value);
        }

        // --- Explicit deferred C# entry points (always queued until safe flush boundary) ---

        public static void EmitDeferred(string eventName) =>
            RilsUnityRuntime.Current?.EventBus.EmitDeferred(eventName);

        public static void EmitDeferredI32(string eventName, int value) =>
            RilsUnityRuntime.Current?.EventBus.EmitDeferredI32(eventName, value);

        public static void EmitDeferredF32(string eventName, float value) =>
            RilsUnityRuntime.Current?.EventBus.EmitDeferredF32(eventName, value);

        public static void EmitDeferredBool(string eventName, bool value) =>
            RilsUnityRuntime.Current?.EventBus.EmitDeferredBool(eventName, value);

        public static void EmitDeferredStr(string eventName, string value) =>
            RilsUnityRuntime.Current?.EventBus.EmitDeferredStr(eventName, value ?? string.Empty);

        public static void EmitDeferredVec3(string eventName, Vector3 value) =>
            RilsUnityRuntime.Current?.EventBus.EmitDeferredVec3(eventName, value);

        public static void EmitDeferredObject(string eventName, GameObject value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            RilsUnityRuntime.Current?.EventBus.EmitDeferredObject(eventName, value);
        }

        public static void SendDeferred(GameObject target, string eventName) =>
            RilsUnityRuntime.Current?.EventBus.SendDeferred(target, eventName);

        public static void SendDeferredI32(GameObject target, string eventName, int value) =>
            RilsUnityRuntime.Current?.EventBus.SendDeferredI32(target, eventName, value);

        public static void SendDeferredF32(GameObject target, string eventName, float value) =>
            RilsUnityRuntime.Current?.EventBus.SendDeferredF32(target, eventName, value);

        public static void SendDeferredBool(GameObject target, string eventName, bool value) =>
            RilsUnityRuntime.Current?.EventBus.SendDeferredBool(target, eventName, value);

        public static void SendDeferredStr(GameObject target, string eventName, string value) =>
            RilsUnityRuntime.Current?.EventBus.SendDeferredStr(target, eventName, value ?? string.Empty);

        public static void SendDeferredVec3(GameObject target, string eventName, Vector3 value) =>
            RilsUnityRuntime.Current?.EventBus.SendDeferredVec3(target, eventName, value);

        public static void SendDeferredObject(GameObject target, string eventName, GameObject value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            RilsUnityRuntime.Current?.EventBus.SendDeferredObject(target, eventName, value);
        }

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

        public static void EmitRaw(string eventTypeName, Action<RilsEventBuilder>? configure = null) =>
            RilsUnityRuntime.Current?.EventBus.EmitTypedRaw(eventTypeName, configure, forceDeferred: false);

        public static void EmitDeferredRaw(string eventTypeName, Action<RilsEventBuilder>? configure = null) =>
            RilsUnityRuntime.Current?.EventBus.EmitTypedRaw(eventTypeName, configure, forceDeferred: true);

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

        public static void Emit<T>(in T evt) where T : struct, IRilsEvent
        {
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.Current?.EventBus.EmitTypedManaged(codec, in evt, forceDeferred: false);
        }

        public static void EmitDeferred<T>(in T evt) where T : struct, IRilsEvent
        {
            IRilsEventCodec<T> codec = RilsEventCodecRegistry.GetRequired<T>();
            RilsUnityRuntime.Current?.EventBus.EmitTypedManaged(codec, in evt, forceDeferred: true);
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
        private const int StackUtf8Limit = 256;

        private struct QueuedEvent
        {
            public bool IsSend;
            public TopicEntry? Topic;
            public TypedTopicEntry? TypedTopic;
            public string? TypedTypeName;
            public ulong PayloadHandle;
            public RilsInstance? PayloadInstance;
            public GameObject? TargetGo;
            public int NameOffset;
            public int NameLength;
            public EventKind Kind;
            public int I32Value;
            public float F32Value;
            public bool BoolValue;
            public Vector3 Vec3Value;
            public GameObject? ObjectValue;
            public int StrOffset;
            public int StrLength;
        }

        private enum EventKind : byte
        {
            Unit = 0,
            I32 = 1,
            F32 = 2,
            Bool = 3,
            Str = 4,
            Vec3 = 5,
            Object = 6,
            Typed = 7,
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

        internal sealed class TopicEntry
        {
            internal readonly string Name;
            internal readonly byte[] Utf8Bytes;
            internal readonly ulong Utf8Hash;
            internal readonly List<RilsBehaviour> RilsSubscribers = new List<RilsBehaviour>(4);

            internal List<Action>? ManagedUnit;
            internal List<Action<int>>? ManagedI32;
            internal List<Action<float>>? ManagedF32;
            internal List<Action<bool>>? ManagedBool;
            internal List<Action<string>>? ManagedStr;
            internal List<Action<Vector3>>? ManagedVec3;
            internal List<Action<GameObject>>? ManagedObject;

            internal TopicEntry(string name, byte[] utf8Bytes, ulong utf8Hash)
            {
                Name = name;
                Utf8Bytes = utf8Bytes;
                Utf8Hash = utf8Hash;
            }

            internal bool IsEmpty =>
                RilsSubscribers.Count == 0
                && (ManagedUnit == null || ManagedUnit.Count == 0)
                && (ManagedI32 == null || ManagedI32.Count == 0)
                && (ManagedF32 == null || ManagedF32.Count == 0)
                && (ManagedBool == null || ManagedBool.Count == 0)
                && (ManagedStr == null || ManagedStr.Count == 0)
                && (ManagedVec3 == null || ManagedVec3.Count == 0)
                && (ManagedObject == null || ManagedObject.Count == 0);
        }

        private readonly RilsUnityRuntime _runtime;
        private readonly Dictionary<string, TopicEntry> _topicsByName =
            new Dictionary<string, TopicEntry>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, List<TopicEntry>> _topicsByHash =
            new Dictionary<ulong, List<TopicEntry>>();
        private readonly Dictionary<RilsBehaviour, HashSet<TopicEntry>> _behaviourTopics =
            new Dictionary<RilsBehaviour, HashSet<TopicEntry>>();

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

        // Zero-GC double-buffered deferred event queue + reusable UTF-8 byte arenas.
        private List<QueuedEvent> _deferredWrite = new List<QueuedEvent>(16);
        private List<QueuedEvent> _deferredRead = new List<QueuedEvent>(16);
        private byte[] _arenaWrite = new byte[1024];
        private int _arenaWriteLen;
        private byte[] _arenaRead = new byte[1024];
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

        internal void SubscribeHost(GameObject host, string eventName)
        {
            if (host == null || string.IsNullOrEmpty(eventName)) return;
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active != null && !active.IsReleased && ReferenceEquals(active.gameObject, host))
            {
                SubscribeBehaviour(active, eventName);
                return;
            }

            List<RilsBehaviour> scratch = _goScratchPool[0];
            scratch.Clear();
            host.GetComponents(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                RilsBehaviour b = scratch[i];
                if (b != null && !b.IsReleased && b.EnsureStateCreated() && b.Methods != null && b.Methods.HasAnyEventHook)
                {
                    SubscribeBehaviour(b, eventName);
                }
            }
            scratch.Clear();
        }

        internal void UnsubscribeHost(GameObject host, string eventName)
        {
            if (host == null || string.IsNullOrEmpty(eventName)) return;
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active != null && ReferenceEquals(active.gameObject, host))
            {
                UnsubscribeBehaviour(active, eventName);
                return;
            }

            List<RilsBehaviour> scratch = _goScratchPool[0];
            scratch.Clear();
            host.GetComponents(scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (scratch[i] != null) UnsubscribeBehaviour(scratch[i], eventName);
            }
            scratch.Clear();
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

        internal void SubscribeBehaviour(RilsBehaviour behaviour, string eventName)
        {
            if (behaviour == null || behaviour.IsReleased || string.IsNullOrEmpty(eventName)) return;
            TopicEntry topic = GetOrCreateTopic(eventName);
            if (!_behaviourTopics.TryGetValue(behaviour, out HashSet<TopicEntry>? topics))
            {
                topics = new HashSet<TopicEntry>();
                _behaviourTopics[behaviour] = topics;
            }
            if (!topics.Add(topic)) return;
            topic.RilsSubscribers.Add(behaviour);
        }

        internal void UnsubscribeBehaviour(RilsBehaviour behaviour, string eventName)
        {
            if (behaviour == null || string.IsNullOrEmpty(eventName)) return;
            if (!_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_behaviourTopics.TryGetValue(behaviour, out HashSet<TopicEntry>? topics))
            {
                if (!topics.Remove(topic)) return;
                if (topics.Count == 0) _behaviourTopics.Remove(behaviour);
            }
            topic.RilsSubscribers.Remove(behaviour);
            PruneTopicIfEmpty(topic);
        }

        internal void UnsubscribeBehaviour(RilsBehaviour behaviour)
        {
            if (behaviour == null) return;
            if (_behaviourTopics.TryGetValue(behaviour, out HashSet<TopicEntry>? topics))
            {
                foreach (TopicEntry topic in topics)
                {
                    topic.RilsSubscribers.Remove(behaviour);
                    PruneTopicIfEmpty(topic);
                }
                _behaviourTopics.Remove(behaviour);
            }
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

        internal void EmitTypedFromRils(RilsRawValue rawTypeName, ulong payloadHandle)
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
                    Kind = EventKind.Typed,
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
                    Kind = EventKind.Typed,
                    TargetGo = target,
                    TypedTypeName = typeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToGameObjectAndDestroy(target, typeName, instance, payloadHandle);
        }

        internal void EmitTypedRaw(string eventTypeName, Action<RilsEventBuilder>? configure, bool forceDeferred)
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
                    Kind = EventKind.Typed,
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
                    Kind = EventKind.Typed,
                    TargetGo = target,
                    TypedTypeName = eventTypeName,
                    PayloadHandle = payloadHandle,
                    PayloadInstance = instance,
                });
                return;
            }
            DispatchTypedToGameObjectAndDestroy(target, eventTypeName, instance, payloadHandle);
        }

        internal void EmitTypedManaged<T>(IRilsEventCodec<T> codec, in T evt, bool forceDeferred) where T : struct, IRilsEvent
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
                    Kind = EventKind.Typed,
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
                    Kind = EventKind.Typed,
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

        private static void ReleaseQueuedTypedPayloads(List<QueuedEvent> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                QueuedEvent ev = list[i];
                if (ev.Kind == EventKind.Typed && ev.PayloadHandle != 0)
                {
                    ev.PayloadInstance?.DestroyScriptValueHandle(ev.PayloadHandle);
                }
            }
        }

        internal void SubscribeManaged(string name, Action handler) => AddManaged(ref GetOrCreateTopic(name).ManagedUnit, handler);
        internal void UnsubscribeManaged(string name, Action handler) => RemoveManaged(name, t => t.ManagedUnit, handler);
        internal void SubscribeManagedI32(string name, Action<int> handler) => AddManaged(ref GetOrCreateTopic(name).ManagedI32, handler);
        internal void UnsubscribeManagedI32(string name, Action<int> handler) => RemoveManaged(name, t => t.ManagedI32, handler);
        internal void SubscribeManagedF32(string name, Action<float> handler) => AddManaged(ref GetOrCreateTopic(name).ManagedF32, handler);
        internal void UnsubscribeManagedF32(string name, Action<float> handler) => RemoveManaged(name, t => t.ManagedF32, handler);
        internal void SubscribeManagedBool(string name, Action<bool> handler) => AddManaged(ref GetOrCreateTopic(name).ManagedBool, handler);
        internal void UnsubscribeManagedBool(string name, Action<bool> handler) => RemoveManaged(name, t => t.ManagedBool, handler);
        internal void SubscribeManagedStr(string name, Action<string> handler) => AddManaged(ref GetOrCreateTopic(name).ManagedStr, handler);
        internal void UnsubscribeManagedStr(string name, Action<string> handler) => RemoveManaged(name, t => t.ManagedStr, handler);
        internal void SubscribeManagedVec3(string name, Action<Vector3> handler) => AddManaged(ref GetOrCreateTopic(name).ManagedVec3, handler);
        internal void UnsubscribeManagedVec3(string name, Action<Vector3> handler) => RemoveManaged(name, t => t.ManagedVec3, handler);
        internal void SubscribeManagedObject(string name, Action<GameObject> handler) => AddManaged(ref GetOrCreateTopic(name).ManagedObject, handler);
        internal void UnsubscribeManagedObject(string name, Action<GameObject> handler) => RemoveManaged(name, t => t.ManagedObject, handler);

        // --- Zero-GC Rils-to-Rils/C# Emit entry points (auto-deferred while executing Rils to prevent borrow conflicts) ---

        internal void EmitFromRils(RilsRawValue rawName)
        {
            if (!TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Unit);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(topic, rawName.ToBorrowedStrRefValue(), EventKind.Unit, default);
                InvokeManagedUnit(topic.ManagedUnit);
            }
            finally { _dispatchDepth--; }
        }

        internal void EmitI32FromRils(RilsRawValue rawName, int value)
        {
            if (!TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.I32, i32Value: value);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(topic, rawName.ToBorrowedStrRefValue(), EventKind.I32, RilsValue.From(value));
                InvokeManagedArg(topic.ManagedI32, value);
            }
            finally { _dispatchDepth--; }
        }

        internal void EmitF32FromRils(RilsRawValue rawName, float value)
        {
            if (!TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.F32, f32Value: value);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(topic, rawName.ToBorrowedStrRefValue(), EventKind.F32, RilsValue.From(value));
                InvokeManagedArg(topic.ManagedF32, value);
            }
            finally { _dispatchDepth--; }
        }

        internal void EmitBoolFromRils(RilsRawValue rawName, bool value)
        {
            if (!TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Bool, boolValue: value);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(topic, rawName.ToBorrowedStrRefValue(), EventKind.Bool, RilsValue.From(value));
                InvokeManagedArg(topic.ManagedBool, value);
            }
            finally { _dispatchDepth--; }
        }

        internal void EmitStrFromRils(RilsRawValue rawName, RilsRawValue rawPayload)
        {
            if (!TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawPayload, out int strOffset, out int strLen);
                EnqueueTopic(topic, EventKind.Str, strOffset: strOffset, strLen: strLen);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(topic, rawName.ToBorrowedStrRefValue(), EventKind.Str, rawPayload.ToBorrowedStrRefValue());
                if (topic.ManagedStr != null && topic.ManagedStr.Count > 0)
                {
                    InvokeManagedArg(topic.ManagedStr, rawPayload.AsStrRef());
                }
            }
            finally { _dispatchDepth--; }
        }

        internal void EmitVec3FromRils(RilsRawValue rawName, RilsRawValue rawVec3)
        {
            if (!TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                var vec = new Vector3(rawVec3.GetInlineF32_0(), rawVec3.GetInlineF32_1(), rawVec3.GetInlineF32_2());
                EnqueueTopic(topic, EventKind.Vec3, vec3Value: vec);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(topic, rawName.ToBorrowedStrRefValue(), EventKind.Vec3, RilsValue.From(rawVec3.AsInlineValue()));
                if (topic.ManagedVec3 != null && topic.ManagedVec3.Count > 0)
                {
                    var vec = new Vector3(rawVec3.GetInlineF32_0(), rawVec3.GetInlineF32_1(), rawVec3.GetInlineF32_2());
                    InvokeManagedArg(topic.ManagedVec3, vec);
                }
            }
            finally { _dispatchDepth--; }
        }

        internal void EmitObjectFromRils(RilsRawValue rawName, RilsRawValue rawHandle, GameObject obj)
        {
            if (obj == null || !TryLookupTopicRaw(rawName, out TopicEntry? topic) || topic == null) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Object, objValue: obj);
                return;
            }
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                DispatchToTopicRils(
                    topic,
                    rawName.ToBorrowedStrRefValue(),
                    EventKind.Object,
                    RilsValue.From(rawHandle.AsHostHandle(_runtime.Handles.SessionId)));
                InvokeManagedArg(topic.ManagedObject, obj);
            }
            finally { _dispatchDepth--; }
        }

        // --- Zero-GC Rils-to-Rils targeted Send entry points (auto-deferred while executing Rils) ---

        internal void SendFromRils(GameObject target, RilsRawValue rawName)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                EnqueueSend(target, nameOff, nameLen, EventKind.Unit);
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(target, rawName.ToBorrowedStrRefValue(), EventKind.Unit, default);
            }
            finally { _dispatchDepth--; }
        }

        internal void SendI32FromRils(GameObject target, RilsRawValue rawName, int value)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                EnqueueSend(target, nameOff, nameLen, EventKind.I32, i32Value: value);
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(target, rawName.ToBorrowedStrRefValue(), EventKind.I32, RilsValue.From(value));
            }
            finally { _dispatchDepth--; }
        }

        internal void SendF32FromRils(GameObject target, RilsRawValue rawName, float value)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                EnqueueSend(target, nameOff, nameLen, EventKind.F32, f32Value: value);
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(target, rawName.ToBorrowedStrRefValue(), EventKind.F32, RilsValue.From(value));
            }
            finally { _dispatchDepth--; }
        }

        internal void SendBoolFromRils(GameObject target, RilsRawValue rawName, bool value)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                EnqueueSend(target, nameOff, nameLen, EventKind.Bool, boolValue: value);
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(target, rawName.ToBorrowedStrRefValue(), EventKind.Bool, RilsValue.From(value));
            }
            finally { _dispatchDepth--; }
        }

        internal void SendStrFromRils(GameObject target, RilsRawValue rawName, RilsRawValue rawPayload)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                AppendRawStrToArena(rawPayload, out int strOff, out int strLen);
                EnqueueSend(target, nameOff, nameLen, EventKind.Str, strOffset: strOff, strLen: strLen);
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(target, rawName.ToBorrowedStrRefValue(), EventKind.Str, rawPayload.ToBorrowedStrRefValue());
            }
            finally { _dispatchDepth--; }
        }

        internal void SendVec3FromRils(GameObject target, RilsRawValue rawName, RilsRawValue rawVec3)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                var vec = new Vector3(rawVec3.GetInlineF32_0(), rawVec3.GetInlineF32_1(), rawVec3.GetInlineF32_2());
                EnqueueSend(target, nameOff, nameLen, EventKind.Vec3, vec3Value: vec);
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(target, rawName.ToBorrowedStrRefValue(), EventKind.Vec3, RilsValue.From(rawVec3.AsInlineValue()));
            }
            finally { _dispatchDepth--; }
        }

        internal void SendObjectFromRils(GameObject target, RilsRawValue rawName, RilsRawValue rawHandle)
        {
            if (target == null) return;
            if (_runtime.IsExecutingRils)
            {
                if (_runtime.Handles.TryResolve(rawHandle.AsHostHandle(_runtime.Handles.SessionId), out GameObject? obj) && obj != null)
                {
                    AppendRawStrToArena(rawName, out int nameOff, out int nameLen);
                    EnqueueSend(target, nameOff, nameLen, EventKind.Object, objValue: obj);
                }
                return;
            }
            if (!TryEnterDispatch("<send>")) return;
            try
            {
                DispatchToGameObject(
                    target,
                    rawName.ToBorrowedStrRefValue(),
                    EventKind.Object,
                    RilsValue.From(rawHandle.AsHostHandle(_runtime.Handles.SessionId)));
            }
            finally { _dispatchDepth--; }
        }

        // --- C#-to-Rils/C# Emit & Send entry points (auto-defer when called re-entrantly from Rils) ---

        internal unsafe void Emit(string eventName)
        {
            if (string.IsNullOrEmpty(eventName) || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Unit);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, EventKind.Unit, default);
                }
                InvokeManagedUnit(topic.ManagedUnit);
            }
            finally { _dispatchDepth--; }
        }

        internal unsafe void EmitI32(string eventName, int value)
        {
            if (string.IsNullOrEmpty(eventName) || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.I32, i32Value: value);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, EventKind.I32, RilsValue.From(value));
                }
                InvokeManagedArg(topic.ManagedI32, value);
            }
            finally { _dispatchDepth--; }
        }

        internal unsafe void EmitF32(string eventName, float value)
        {
            if (string.IsNullOrEmpty(eventName) || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.F32, f32Value: value);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, EventKind.F32, RilsValue.From(value));
                }
                InvokeManagedArg(topic.ManagedF32, value);
            }
            finally { _dispatchDepth--; }
        }

        internal unsafe void EmitBool(string eventName, bool value)
        {
            if (string.IsNullOrEmpty(eventName) || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Bool, boolValue: value);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, EventKind.Bool, RilsValue.From(value));
                }
                InvokeManagedArg(topic.ManagedBool, value);
            }
            finally { _dispatchDepth--; }
        }

        internal unsafe void EmitStr(string eventName, string value)
        {
            if (string.IsNullOrEmpty(eventName) || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                AppendStringToArena(value, out int strOff, out int strLen);
                EnqueueTopic(topic, EventKind.Str, strOffset: strOff, strLen: strLen);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
                    if (maxBytes <= StackUtf8Limit)
                    {
                        byte* stackBuf = stackalloc byte[StackUtf8Limit];
                        int written = EncodeUtf8(value, stackBuf, StackUtf8Limit);
                        RilsValue payloadVal = RilsValue.FromBorrowedStrRef((ulong)stackBuf, (ulong)written);
                        DispatchToTopicRils(topic, nameVal, EventKind.Str, payloadVal);
                    }
                    else
                    {
                        byte[] heapBuf = Encoding.UTF8.GetBytes(value);
                        fixed (byte* payloadPtr = heapBuf)
                        {
                            RilsValue payloadVal = RilsValue.FromBorrowedStrRef((ulong)payloadPtr, (ulong)heapBuf.Length);
                            DispatchToTopicRils(topic, nameVal, EventKind.Str, payloadVal);
                        }
                    }
                }
                InvokeManagedArg(topic.ManagedStr, value);
            }
            finally { _dispatchDepth--; }
        }

        internal unsafe void EmitVec3(string eventName, Vector3 value)
        {
            if (string.IsNullOrEmpty(eventName) || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Vec3, vec3Value: value);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(RilsInlineValue.FromF32(value.x, value.y, value.z));
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, EventKind.Vec3, payload);
                }
                InvokeManagedArg(topic.ManagedVec3, value);
            }
            finally { _dispatchDepth--; }
        }

        internal unsafe void EmitObject(string eventName, GameObject value)
        {
            if (string.IsNullOrEmpty(eventName) || value == null || !_topicsByName.TryGetValue(eventName, out TopicEntry? topic)) return;
            if (_runtime.IsExecutingRils)
            {
                EnqueueTopic(topic, EventKind.Object, objValue: value);
                return;
            }
            if (!TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(_runtime.AcquireObjectHandle(value));
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, EventKind.Object, payload);
                }
                InvokeManagedArg(topic.ManagedObject, value);
            }
            finally { _dispatchDepth--; }
        }

        internal void Send(GameObject target, string eventName)
        {
            if (_runtime.IsExecutingRils) { SendDeferred(target, eventName); return; }
            SendManagedWithPayload(target, eventName, EventKind.Unit, default);
        }

        internal void SendI32(GameObject target, string eventName, int value)
        {
            if (_runtime.IsExecutingRils) { SendDeferredI32(target, eventName, value); return; }
            SendManagedWithPayload(target, eventName, EventKind.I32, RilsValue.From(value));
        }

        internal void SendF32(GameObject target, string eventName, float value)
        {
            if (_runtime.IsExecutingRils) { SendDeferredF32(target, eventName, value); return; }
            SendManagedWithPayload(target, eventName, EventKind.F32, RilsValue.From(value));
        }

        internal void SendBool(GameObject target, string eventName, bool value)
        {
            if (_runtime.IsExecutingRils) { SendDeferredBool(target, eventName, value); return; }
            SendManagedWithPayload(target, eventName, EventKind.Bool, RilsValue.From(value));
        }

        internal unsafe void SendStr(GameObject target, string eventName, string value)
        {
            if (_runtime.IsExecutingRils) { SendDeferredStr(target, eventName, value); return; }
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                int nameMax = Encoding.UTF8.GetMaxByteCount(eventName.Length);
                int valMax = Encoding.UTF8.GetMaxByteCount(value.Length);
                if (nameMax <= StackUtf8Limit && valMax <= StackUtf8Limit)
                {
                    byte* nameBuf = stackalloc byte[StackUtf8Limit];
                    byte* valBuf = stackalloc byte[StackUtf8Limit];
                    int nameLen = EncodeUtf8(eventName, nameBuf, StackUtf8Limit);
                    int valLen = EncodeUtf8(value, valBuf, StackUtf8Limit);
                    DispatchToGameObject(
                        target,
                        RilsValue.FromBorrowedStrRef((ulong)nameBuf, (ulong)nameLen),
                        EventKind.Str,
                        RilsValue.FromBorrowedStrRef((ulong)valBuf, (ulong)valLen));
                }
                else
                {
                    byte[] nameBytes = Encoding.UTF8.GetBytes(eventName);
                    byte[] valBytes = Encoding.UTF8.GetBytes(value);
                    fixed (byte* namePtr = nameBytes)
                    fixed (byte* valPtr = valBytes)
                    {
                        DispatchToGameObject(
                            target,
                            RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)nameBytes.Length),
                            EventKind.Str,
                            RilsValue.FromBorrowedStrRef((ulong)valPtr, (ulong)valBytes.Length));
                    }
                }
            }
            finally { _dispatchDepth--; }
        }

        internal void SendVec3(GameObject target, string eventName, Vector3 value)
        {
            if (_runtime.IsExecutingRils) { SendDeferredVec3(target, eventName, value); return; }
            SendManagedWithPayload(target, eventName, EventKind.Vec3, RilsValue.From(RilsInlineValue.FromF32(value.x, value.y, value.z)));
        }

        internal void SendObject(GameObject target, string eventName, GameObject value)
        {
            if (value == null) return;
            if (_runtime.IsExecutingRils) { SendDeferredObject(target, eventName, value); return; }
            SendManagedWithPayload(target, eventName, EventKind.Object, RilsValue.From(_runtime.AcquireObjectHandle(value)));
        }

        // --- Explicit deferred queue entry points ---

        internal void EmitDeferred(string eventName)
        {
            if (!string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
                EnqueueTopic(topic, EventKind.Unit);
        }

        internal void EmitDeferredI32(string eventName, int value)
        {
            if (!string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
                EnqueueTopic(topic, EventKind.I32, i32Value: value);
        }

        internal void EmitDeferredF32(string eventName, float value)
        {
            if (!string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
                EnqueueTopic(topic, EventKind.F32, f32Value: value);
        }

        internal void EmitDeferredBool(string eventName, bool value)
        {
            if (!string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
                EnqueueTopic(topic, EventKind.Bool, boolValue: value);
        }

        internal void EmitDeferredStr(string eventName, string value)
        {
            if (!string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
            {
                AppendStringToArena(value, out int strOff, out int strLen);
                EnqueueTopic(topic, EventKind.Str, strOffset: strOff, strLen: strLen);
            }
        }

        internal void EmitDeferredVec3(string eventName, Vector3 value)
        {
            if (!string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
                EnqueueTopic(topic, EventKind.Vec3, vec3Value: value);
        }

        internal void EmitDeferredObject(string eventName, GameObject value)
        {
            if (value != null && !string.IsNullOrEmpty(eventName) && _topicsByName.TryGetValue(eventName, out TopicEntry? topic))
                EnqueueTopic(topic, EventKind.Object, objValue: value);
        }

        internal void SendDeferred(GameObject target, string eventName)
        {
            if (target == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.Unit);
        }

        internal void SendDeferredI32(GameObject target, string eventName, int value)
        {
            if (target == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.I32, i32Value: value);
        }

        internal void SendDeferredF32(GameObject target, string eventName, float value)
        {
            if (target == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.F32, f32Value: value);
        }

        internal void SendDeferredBool(GameObject target, string eventName, bool value)
        {
            if (target == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.Bool, boolValue: value);
        }

        internal void SendDeferredStr(GameObject target, string eventName, string value)
        {
            if (target == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            AppendStringToArena(value, out int strOff, out int strLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.Str, strOffset: strOff, strLen: strLen);
        }

        internal void SendDeferredVec3(GameObject target, string eventName, Vector3 value)
        {
            if (target == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.Vec3, vec3Value: value);
        }

        internal void SendDeferredObject(GameObject target, string eventName, GameObject value)
        {
            if (target == null || value == null || string.IsNullOrEmpty(eventName)) return;
            AppendStringToArena(eventName, out int nameOff, out int nameLen);
            EnqueueSend(target, nameOff, nameLen, EventKind.Object, objValue: value);
        }

        /// Drains all queued deferred events in FIFO waves once no Rils hook holds `&mut self`.
        internal unsafe void FlushDeferred()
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
                            _arenaWriteLen = 0;
                            break;
                        }

                        // Swap front/back double buffers so cascading events emitted during this wave queue cleanly.
                        (_deferredWrite, _deferredRead) = (_deferredRead, _deferredWrite);
                        (_arenaWrite, _arenaRead) = (_arenaRead, _arenaWrite);
                        _arenaWriteLen = 0;
                        _deferredWrite.Clear();

                        int count = _deferredRead.Count;
                        fixed (byte* arenaPtr = _arenaRead)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                QueuedEvent ev = _deferredRead[i];
                                DispatchQueuedEvent(ev, arenaPtr);
                            }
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

        private unsafe void DispatchQueuedEvent(in QueuedEvent ev, byte* arenaPtr)
        {
            if (ev.Kind == EventKind.Typed)
            {
                if (ev.PayloadHandle == 0) return;
                RilsInstance? instance = ev.PayloadInstance;
                if (instance == null || instance.IsDisposed) return;
                if (ev.IsSend)
                {
                    DispatchTypedToGameObjectAndDestroy(
                        ev.TargetGo!,
                        ev.TypedTypeName ?? string.Empty,
                        instance,
                        ev.PayloadHandle);
                }
                else if (ev.TypedTopic != null)
                {
                    DispatchTypedToTopicAndDestroy(ev.TypedTopic, instance, ev.PayloadHandle);
                }
                else
                {
                    instance.DestroyScriptValueHandle(ev.PayloadHandle);
                }
                return;
            }

            if (ev.IsSend)
            {
                if (ev.TargetGo == null) return;
                if (!TryEnterDispatch("<deferred_send>")) return;
                try
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef(
                        (ulong)(arenaPtr + ev.NameOffset),
                        (ulong)ev.NameLength);
                    if (!TryBuildQueuedPayload(ev, arenaPtr, out RilsValue payload)) return;
                    DispatchToGameObject(ev.TargetGo, nameVal, ev.Kind, payload);
                }
                finally { _dispatchDepth--; }
                return;
            }

            TopicEntry? topic = ev.Topic;
            if (topic == null || topic.IsEmpty) return;
            if (!TryEnterDispatch(topic.Name)) return;
            try
            {
                if (!TryBuildQueuedPayload(ev, arenaPtr, out RilsValue payload)) return;
                fixed (byte* namePtr = topic.Utf8Bytes)
                {
                    RilsValue nameVal = RilsValue.FromBorrowedStrRef((ulong)namePtr, (ulong)topic.Utf8Bytes.Length);
                    DispatchToTopicRils(topic, nameVal, ev.Kind, payload);
                }
                switch (ev.Kind)
                {
                    case EventKind.Unit: InvokeManagedUnit(topic.ManagedUnit); break;
                    case EventKind.I32: InvokeManagedArg(topic.ManagedI32, ev.I32Value); break;
                    case EventKind.F32: InvokeManagedArg(topic.ManagedF32, ev.F32Value); break;
                    case EventKind.Bool: InvokeManagedArg(topic.ManagedBool, ev.BoolValue); break;
                    case EventKind.Str:
                        if (topic.ManagedStr != null && topic.ManagedStr.Count > 0)
                        {
                            string strVal = ev.StrLength == 0
                                ? string.Empty
                                : Encoding.UTF8.GetString(_arenaRead, ev.StrOffset, ev.StrLength);
                            InvokeManagedArg(topic.ManagedStr, strVal);
                        }
                        break;
                    case EventKind.Vec3: InvokeManagedArg(topic.ManagedVec3, ev.Vec3Value); break;
                    case EventKind.Object:
                        if (ev.ObjectValue != null) InvokeManagedArg(topic.ManagedObject, ev.ObjectValue);
                        break;
                }
            }
            finally { _dispatchDepth--; }
        }

        private unsafe bool TryBuildQueuedPayload(in QueuedEvent ev, byte* arenaPtr, out RilsValue payload)
        {
            switch (ev.Kind)
            {
                case EventKind.Unit:
                    payload = default;
                    return true;
                case EventKind.I32:
                    payload = RilsValue.From(ev.I32Value);
                    return true;
                case EventKind.F32:
                    payload = RilsValue.From(ev.F32Value);
                    return true;
                case EventKind.Bool:
                    payload = RilsValue.From(ev.BoolValue);
                    return true;
                case EventKind.Str:
                    payload = RilsValue.FromBorrowedStrRef(
                        (ulong)(arenaPtr + ev.StrOffset),
                        (ulong)ev.StrLength);
                    return true;
                case EventKind.Vec3:
                    payload = RilsValue.From(RilsInlineValue.FromF32(ev.Vec3Value.x, ev.Vec3Value.y, ev.Vec3Value.z));
                    return true;
                case EventKind.Object:
                    if (ev.ObjectValue == null)
                    {
                        payload = default;
                        return false;
                    }
                    payload = RilsValue.From(_runtime.AcquireObjectHandle(ev.ObjectValue));
                    return true;
                default:
                    payload = default;
                    return false;
            }
        }

        private void EnqueueTopic(
            TopicEntry topic,
            EventKind kind,
            int i32Value = 0,
            float f32Value = 0f,
            bool boolValue = false,
            Vector3 vec3Value = default,
            GameObject? objValue = null,
            int strOffset = 0,
            int strLen = 0)
        {
            _deferredWrite.Add(new QueuedEvent
            {
                IsSend = false,
                Topic = topic,
                Kind = kind,
                I32Value = i32Value,
                F32Value = f32Value,
                BoolValue = boolValue,
                Vec3Value = vec3Value,
                ObjectValue = objValue,
                StrOffset = strOffset,
                StrLength = strLen,
            });
        }

        private void EnqueueSend(
            GameObject target,
            int nameOffset,
            int nameLength,
            EventKind kind,
            int i32Value = 0,
            float f32Value = 0f,
            bool boolValue = false,
            Vector3 vec3Value = default,
            GameObject? objValue = null,
            int strOffset = 0,
            int strLen = 0)
        {
            _deferredWrite.Add(new QueuedEvent
            {
                IsSend = true,
                TargetGo = target,
                NameOffset = nameOffset,
                NameLength = nameLength,
                Kind = kind,
                I32Value = i32Value,
                F32Value = f32Value,
                BoolValue = boolValue,
                Vec3Value = vec3Value,
                ObjectValue = objValue,
                StrOffset = strOffset,
                StrLength = strLen,
            });
        }

        private unsafe void AppendRawStrToArena(RilsRawValue raw, out int offset, out int length)
        {
            if (raw.Tag == RilsValueTag.StrRef)
            {
                int len = checked((int)raw.High);
                if (len == 0)
                {
                    offset = 0;
                    length = 0;
                    return;
                }
                EnsureArenaWriteCapacity(_arenaWriteLen + len);
                offset = _arenaWriteLen;
                length = len;
                fixed (byte* dst = &_arenaWrite[offset])
                {
                    Buffer.MemoryCopy((byte*)raw.Low, dst, len, len);
                }
                _arenaWriteLen += len;
                return;
            }
            AppendStringToArena(raw.AsStrRef(), out offset, out length);
        }

        private void AppendStringToArena(string text, out int offset, out int length)
        {
            if (string.IsNullOrEmpty(text))
            {
                offset = 0;
                length = 0;
                return;
            }
            int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
            EnsureArenaWriteCapacity(_arenaWriteLen + maxBytes);
            offset = _arenaWriteLen;
            length = Encoding.UTF8.GetBytes(text, 0, text.Length, _arenaWrite, offset);
            _arenaWriteLen += length;
        }

        private void EnsureArenaWriteCapacity(int required)
        {
            if (required <= _arenaWrite.Length) return;
            int nextSize = _arenaWrite.Length * 2;
            while (nextSize < required) nextSize *= 2;
            Array.Resize(ref _arenaWrite, nextSize);
        }

        private unsafe void SendManagedWithPayload(GameObject target, string eventName, EventKind kind, RilsValue payload)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                int maxBytes = Encoding.UTF8.GetMaxByteCount(eventName.Length);
                if (maxBytes <= StackUtf8Limit)
                {
                    byte* buf = stackalloc byte[StackUtf8Limit];
                    int len = EncodeUtf8(eventName, buf, StackUtf8Limit);
                    DispatchToGameObject(target, RilsValue.FromBorrowedStrRef((ulong)buf, (ulong)len), kind, payload);
                }
                else
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(eventName);
                    fixed (byte* ptr = bytes)
                    {
                        DispatchToGameObject(target, RilsValue.FromBorrowedStrRef((ulong)ptr, (ulong)bytes.Length), kind, payload);
                    }
                }
            }
            finally { _dispatchDepth--; }
        }

        internal sealed class HotReloadSnapshot
        {
            internal sealed class NamedTopicSnapshot
            {
                internal readonly string Name;
                internal readonly List<RilsBehaviour> RilsSubscribers;
                internal readonly List<Action>? ManagedUnit;
                internal readonly List<Action<int>>? ManagedI32;
                internal readonly List<Action<float>>? ManagedF32;
                internal readonly List<Action<bool>>? ManagedBool;
                internal readonly List<Action<string>>? ManagedStr;
                internal readonly List<Action<Vector3>>? ManagedVec3;
                internal readonly List<Action<GameObject>>? ManagedObject;

                internal NamedTopicSnapshot(TopicEntry entry)
                {
                    Name = entry.Name;
                    RilsSubscribers = new List<RilsBehaviour>(entry.RilsSubscribers);
                    ManagedUnit = entry.ManagedUnit != null ? new List<Action>(entry.ManagedUnit) : null;
                    ManagedI32 = entry.ManagedI32 != null ? new List<Action<int>>(entry.ManagedI32) : null;
                    ManagedF32 = entry.ManagedF32 != null ? new List<Action<float>>(entry.ManagedF32) : null;
                    ManagedBool = entry.ManagedBool != null ? new List<Action<bool>>(entry.ManagedBool) : null;
                    ManagedStr = entry.ManagedStr != null ? new List<Action<string>>(entry.ManagedStr) : null;
                    ManagedVec3 = entry.ManagedVec3 != null ? new List<Action<Vector3>>(entry.ManagedVec3) : null;
                    ManagedObject = entry.ManagedObject != null ? new List<Action<GameObject>>(entry.ManagedObject) : null;
                }

                internal bool HasManagedHandlers =>
                    (ManagedUnit != null && ManagedUnit.Count > 0)
                    || (ManagedI32 != null && ManagedI32.Count > 0)
                    || (ManagedF32 != null && ManagedF32.Count > 0)
                    || (ManagedBool != null && ManagedBool.Count > 0)
                    || (ManagedStr != null && ManagedStr.Count > 0)
                    || (ManagedVec3 != null && ManagedVec3.Count > 0)
                    || (ManagedObject != null && ManagedObject.Count > 0);
            }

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

            internal readonly List<NamedTopicSnapshot> NamedTopics = new List<NamedTopicSnapshot>();
            internal readonly List<TypedTopicSnapshot> TypedTopics = new List<TypedTopicSnapshot>();

            internal bool HasAnyManagedSubscriptions
            {
                get
                {
                    for (int i = 0; i < NamedTopics.Count; i++)
                        if (NamedTopics[i].HasManagedHandlers) return true;
                    for (int i = 0; i < TypedTopics.Count; i++)
                        if (TypedTopics[i].HasManagedHandlers) return true;
                    return false;
                }
            }
        }

        internal HotReloadSnapshot CaptureHotReloadSnapshot()
        {
            var snapshot = new HotReloadSnapshot();
            foreach (TopicEntry entry in _topicsByName.Values)
            {
                if (!entry.IsEmpty)
                {
                    snapshot.NamedTopics.Add(new HotReloadSnapshot.NamedTopicSnapshot(entry));
                }
            }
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

            for (int i = 0; i < snapshot.NamedTopics.Count; i++)
            {
                HotReloadSnapshot.NamedTopicSnapshot saved = snapshot.NamedTopics[i];
                if (saved.HasManagedHandlers)
                {
                    TopicEntry topic = GetOrCreateTopic(saved.Name);
                    if (saved.ManagedUnit != null && saved.ManagedUnit.Count > 0)
                        (topic.ManagedUnit ??= new List<Action>()).AddRange(saved.ManagedUnit);
                    if (saved.ManagedI32 != null && saved.ManagedI32.Count > 0)
                        (topic.ManagedI32 ??= new List<Action<int>>()).AddRange(saved.ManagedI32);
                    if (saved.ManagedF32 != null && saved.ManagedF32.Count > 0)
                        (topic.ManagedF32 ??= new List<Action<float>>()).AddRange(saved.ManagedF32);
                    if (saved.ManagedBool != null && saved.ManagedBool.Count > 0)
                        (topic.ManagedBool ??= new List<Action<bool>>()).AddRange(saved.ManagedBool);
                    if (saved.ManagedStr != null && saved.ManagedStr.Count > 0)
                        (topic.ManagedStr ??= new List<Action<string>>()).AddRange(saved.ManagedStr);
                    if (saved.ManagedVec3 != null && saved.ManagedVec3.Count > 0)
                        (topic.ManagedVec3 ??= new List<Action<Vector3>>()).AddRange(saved.ManagedVec3);
                    if (saved.ManagedObject != null && saved.ManagedObject.Count > 0)
                        (topic.ManagedObject ??= new List<Action<GameObject>>()).AddRange(saved.ManagedObject);
                }

                for (int j = 0; j < saved.RilsSubscribers.Count; j++)
                {
                    RilsBehaviour b = saved.RilsSubscribers[j];
                    if (b != null
                        && !b.IsReleased
                        && b.HasLiveState
                        && b.Methods != null
                        && b.Methods.HasAnyEventHook)
                    {
                        SubscribeBehaviour(b, saved.Name);
                    }
                }
            }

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
            _topicsByName.Clear();
            _topicsByHash.Clear();
            _behaviourTopics.Clear();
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
            _arenaWriteLen = 0;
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

        private void DispatchToTopicRils(TopicEntry topic, RilsValue nameVal, EventKind kind, RilsValue payload)
        {
            bool trace = RilsDiagnosticsHub.ShouldRecordEvents;
            long traceStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            string senderName = trace ? FormatSenderName() : string.Empty;
            int receiverCount = 0;

            List<RilsBehaviour> list = topic.RilsSubscribers;
            int count = list.Count;
            if (count > 0)
            {
                List<RilsBehaviour> snapshot = _rilsSnapshotPool[_dispatchDepth - 1];
                snapshot.Clear();
                for (int i = 0; i < count; i++)
                {
                    snapshot.Add(list[i]);
                }

                try
                {
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        RilsBehaviour b = snapshot[i];
                        if (b == null || b.IsReleased || !b.isActiveAndEnabled || !b.HasLiveState) continue;
                        if (InvokeBehaviourEvent(b, nameVal, kind, payload))
                        {
                            receiverCount++;
                        }
                    }
                }
                finally
                {
                    snapshot.Clear();
                }
            }

            if (trace)
            {
                int managedCount = CountManagedSubscribers(topic, kind);
                double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - traceStart)
                    * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                RilsDiagnosticsHub.RecordEventTrace(
                    RilsEventTraceMode.Broadcast,
                    _isFlushing,
                    topic.Name,
                    string.Empty,
                    senderName,
                    FormatLegacyPayloadSummary(kind, payload),
                    receiverCount + managedCount,
                    elapsedMs);
            }
        }

        private void DispatchToGameObject(GameObject target, RilsValue nameVal, EventKind kind, RilsValue payload)
        {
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
                            if (InvokeBehaviourEvent(b, nameVal, kind, payload))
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
                                if (InvokeBehaviourEvent(b, nameVal, kind, payload))
                                {
                                    receiverCount++;
                                }
                            }
                        }
                    }
                    finally
                    {
                        snapshot.Clear();
                    }
                    return;
                }

                // Fallback for unawakened GameObjects not yet in `_behavioursByGameObjectId`:
                // zero-GC `GetComponents(List<T>)` overload lazily creates state (which populates the index).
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
                        if (InvokeBehaviourEvent(b, nameVal, kind, payload))
                        {
                            receiverCount++;
                        }
                    }
                }
                finally
                {
                    scratch.Clear();
                }
            }
            finally
            {
                if (trace)
                {
                    double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - traceStart)
                        * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
                    RilsDiagnosticsHub.RecordEventTrace(
                        RilsEventTraceMode.Send,
                        _isFlushing,
                        ReadEventNameForTrace(nameVal),
                        targetName,
                        senderName,
                        FormatLegacyPayloadSummary(kind, payload),
                        receiverCount,
                        elapsedMs);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool InvokeBehaviourEvent(RilsBehaviour b, RilsValue nameVal, EventKind kind, RilsValue payload)
        {
            RilsUnityRuntime.BehaviourMethodTable? methods = b.Methods;
            RilsUnityRuntime.LoadedProgram? program = b.Program;
            RilsScriptValue? state = b.State;
            if (methods == null || !methods.HasAnyEventHook || program == null || state == null) return false;

            switch (kind)
            {
                case EventKind.Unit:
                    if (methods.OnEvent.IsValid)
                    {
                        program.InvokeEvent2(_runtime.Output, _runtime, b, state, methods.OnEvent, b.SelfValue, nameVal, "on_event");
                        return true;
                    }
                    break;
                case EventKind.I32:
                    if (methods.OnEventI32.IsValid)
                    {
                        program.InvokeEvent3(_runtime.Output, _runtime, b, state, methods.OnEventI32, b.SelfValue, nameVal, payload, "on_event_i32");
                        return true;
                    }
                    break;
                case EventKind.F32:
                    if (methods.OnEventF32.IsValid)
                    {
                        program.InvokeEvent3(_runtime.Output, _runtime, b, state, methods.OnEventF32, b.SelfValue, nameVal, payload, "on_event_f32");
                        return true;
                    }
                    break;
                case EventKind.Bool:
                    if (methods.OnEventBool.IsValid)
                    {
                        program.InvokeEvent3(_runtime.Output, _runtime, b, state, methods.OnEventBool, b.SelfValue, nameVal, payload, "on_event_bool");
                        return true;
                    }
                    break;
                case EventKind.Str:
                    if (methods.OnEventStr.IsValid)
                    {
                        program.InvokeEvent3(_runtime.Output, _runtime, b, state, methods.OnEventStr, b.SelfValue, nameVal, payload, "on_event_str");
                        return true;
                    }
                    break;
                case EventKind.Vec3:
                    if (methods.OnEventVec3.IsValid)
                    {
                        program.InvokeEvent3(_runtime.Output, _runtime, b, state, methods.OnEventVec3, b.SelfValue, nameVal, payload, "on_event_vec3");
                        return true;
                    }
                    break;
                case EventKind.Object:
                    if (methods.OnEventObject.IsValid)
                    {
                        program.InvokeEvent3(_runtime.Output, _runtime, b, state, methods.OnEventObject, b.SelfValue, nameVal, payload, "on_event_object");
                        return true;
                    }
                    break;
            }
            return false;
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

            foreach (KeyValuePair<string, TopicEntry> pair in _topicsByName)
            {
                TopicEntry topic = pair.Value;
                if (topic.IsEmpty) continue;
                int managedCount =
                    (topic.ManagedUnit?.Count ?? 0)
                    + (topic.ManagedI32?.Count ?? 0)
                    + (topic.ManagedF32?.Count ?? 0)
                    + (topic.ManagedBool?.Count ?? 0)
                    + (topic.ManagedStr?.Count ?? 0)
                    + (topic.ManagedVec3?.Count ?? 0)
                    + (topic.ManagedObject?.Count ?? 0);
                var labels = new List<string>(topic.RilsSubscribers.Count + (managedCount > 0 ? 1 : 0));
                for (int i = 0; i < topic.RilsSubscribers.Count; i++)
                {
                    RilsBehaviour b = topic.RilsSubscribers[i];
                    if (b == null) continue;
                    string entry = b.Entry != null ? b.Entry.EntryId : "?";
                    labels.Add($"{b.name} ({entry})");
                }
                if (managedCount > 0)
                {
                    labels.Add($"C# Listener x{managedCount}");
                }
                output.Add(new RilsEventSubscriptionInfo(
                    topic.Name,
                    isTyped: false,
                    topic.RilsSubscribers.Count,
                    managedCount,
                    labels.ToArray()));
            }

            output.Sort((a, b) =>
            {
                if (a.IsTyped != b.IsTyped) return a.IsTyped ? -1 : 1;
                return string.Compare(a.EventName, b.EventName, StringComparison.Ordinal);
            });
        }

        private string FormatSenderName()
        {
            RilsBehaviour? active = _runtime.ActiveBehaviour;
            if (active == null) return "C#";
            string entry = active.Entry != null ? active.Entry.EntryId : string.Empty;
            return string.IsNullOrEmpty(entry) ? active.name : $"{active.name} ({entry})";
        }

        private static int CountManagedSubscribers(TopicEntry topic, EventKind kind) => kind switch
        {
            EventKind.Unit => topic.ManagedUnit?.Count ?? 0,
            EventKind.I32 => topic.ManagedI32?.Count ?? 0,
            EventKind.F32 => topic.ManagedF32?.Count ?? 0,
            EventKind.Bool => topic.ManagedBool?.Count ?? 0,
            EventKind.Str => topic.ManagedStr?.Count ?? 0,
            EventKind.Vec3 => topic.ManagedVec3?.Count ?? 0,
            EventKind.Object => topic.ManagedObject?.Count ?? 0,
            _ => 0,
        };

        private static string ReadEventNameForTrace(RilsValue nameVal)
        {
            string name = nameVal.ReadStrRefDiagnostic(128);
            return string.IsNullOrEmpty(name) ? "<event>" : name;
        }

        private string FormatLegacyPayloadSummary(EventKind kind, RilsValue payload)
        {
            switch (kind)
            {
                case EventKind.Unit: return "()";
                case EventKind.I32: return payload.AsI32().ToString();
                case EventKind.F32: return payload.AsF32().ToString("G5");
                case EventKind.Bool: return payload.AsBool() ? "true" : "false";
                case EventKind.Str:
                    return $"\"{payload.ReadStrRefDiagnostic(64)}\"";
                case EventKind.Vec3:
                    RilsInlineValue iv = payload.AsInlineValue();
                    return $"({iv.GetF32(0):F2}, {iv.GetF32(1):F2}, {iv.GetF32(2):F2})";
                case EventKind.Object:
                    if (_runtime.Handles.TryResolve(payload.AsHostHandle(_runtime.Handles.SessionId), out GameObject? go) && go != null)
                    {
                        return $"GameObject({go.name})";
                    }
                    return "GameObject(<destroyed>)";
                default:
                    return string.Empty;
            }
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

        private TopicEntry GetOrCreateTopic(string name)
        {
            if (_topicsByName.TryGetValue(name, out TopicEntry? existing))
            {
                return existing;
            }
            byte[] utf8 = Encoding.UTF8.GetBytes(name);
            ulong hash = HashUtf8(utf8);
            var created = new TopicEntry(name, utf8, hash);
            _topicsByName[name] = created;
            if (!_topicsByHash.TryGetValue(hash, out List<TopicEntry>? bucket))
            {
                bucket = new List<TopicEntry>(1);
                _topicsByHash[hash] = bucket;
            }
            bucket.Add(created);
            return created;
        }

        private void PruneTopicIfEmpty(TopicEntry topic)
        {
            if (!topic.IsEmpty) return;
            _topicsByName.Remove(topic.Name);
            if (_topicsByHash.TryGetValue(topic.Utf8Hash, out List<TopicEntry>? bucket))
            {
                bucket.Remove(topic);
                if (bucket.Count == 0) _topicsByHash.Remove(topic.Utf8Hash);
            }
        }

        private unsafe bool TryLookupTopicRaw(RilsRawValue rawName, out TopicEntry? topic)
        {
            if (_topicsByHash.Count == 0)
            {
                topic = null;
                return false;
            }
            if (rawName.IsBorrowedStrRef)
            {
                int len = checked((int)rawName.High);
                if (len == 0)
                {
                    topic = null;
                    return false;
                }
                byte* ptr = (byte*)rawName.Low;
                ulong hash = HashUtf8Ptr(ptr, len);
                if (_topicsByHash.TryGetValue(hash, out List<TopicEntry>? bucket))
                {
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        TopicEntry candidate = bucket[i];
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
            string fallbackName = rawName.AsStrRef();
            return _topicsByName.TryGetValue(fallbackName, out topic);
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe int EncodeUtf8(string text, byte* dst, int capacity)
        {
            if (text.Length == 0) return 0;
            fixed (char* src = text)
            {
                return Encoding.UTF8.GetBytes(src, text.Length, dst, capacity);
            }
        }

        private static void AddManaged<T>(ref List<T>? list, T handler) where T : Delegate
        {
            if (list == null) list = new List<T>(2);
            if (!list.Contains(handler)) list.Add(handler);
        }

        private void RemoveManaged<T>(string name, Func<TopicEntry, List<T>?> selector, T handler) where T : Delegate
        {
            if (!_topicsByName.TryGetValue(name, out TopicEntry? topic)) return;
            List<T>? list = selector(topic);
            if (list != null)
            {
                list.Remove(handler);
                PruneTopicIfEmpty(topic);
            }
        }

        private static void InvokeManagedUnit(List<Action>? list)
        {
            if (list == null || list.Count == 0) return;
            if (list.Count == 1)
            {
                try { list[0](); }
                catch (Exception ex) { Debug.LogException(ex); }
                return;
            }
            Action[] snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i](); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        private static void InvokeManagedArg<TArg>(List<Action<TArg>>? list, TArg arg)
        {
            if (list == null || list.Count == 0) return;
            if (list.Count == 1)
            {
                try { list[0](arg); }
                catch (Exception ex) { Debug.LogException(ex); }
                return;
            }
            Action<TArg>[] snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i](arg); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }
    }
}
