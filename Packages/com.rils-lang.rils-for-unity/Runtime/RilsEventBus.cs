#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;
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
    }

    internal sealed class RilsEventBusState
    {
        private const int MaxDispatchDepth = 16;

        private readonly RilsUnityRuntime _runtime;
        private readonly Dictionary<string, List<RilsBehaviour>> _rilsSubscribers =
            new Dictionary<string, List<RilsBehaviour>>(StringComparer.Ordinal);
        private readonly Dictionary<RilsBehaviour, HashSet<string>> _behaviourTopics =
            new Dictionary<RilsBehaviour, HashSet<string>>();

        private readonly Dictionary<string, List<Action>> _managedUnit =
            new Dictionary<string, List<Action>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<int>>> _managedI32 =
            new Dictionary<string, List<Action<int>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<float>>> _managedF32 =
            new Dictionary<string, List<Action<float>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<bool>>> _managedBool =
            new Dictionary<string, List<Action<bool>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<string>>> _managedStr =
            new Dictionary<string, List<Action<string>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<Vector3>>> _managedVec3 =
            new Dictionary<string, List<Action<Vector3>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<GameObject>>> _managedObject =
            new Dictionary<string, List<Action<GameObject>>>(StringComparer.Ordinal);

        private int _dispatchDepth;

        internal RilsEventBusState(RilsUnityRuntime runtime)
        {
            _runtime = runtime;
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

            RilsBehaviour[] behaviours = host.GetComponents<RilsBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                RilsBehaviour b = behaviours[i];
                if (b != null && !b.IsReleased && b.EnsureStateCreated() && b.Methods != null && b.Methods.HasAnyEventHook)
                {
                    SubscribeBehaviour(b, eventName);
                }
            }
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

            RilsBehaviour[] behaviours = host.GetComponents<RilsBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                if (behaviours[i] != null)
                {
                    UnsubscribeBehaviour(behaviours[i], eventName);
                }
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

            RilsBehaviour[] behaviours = host.GetComponents<RilsBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                if (behaviours[i] != null)
                {
                    UnsubscribeBehaviour(behaviours[i]);
                }
            }
        }

        internal void SubscribeBehaviour(RilsBehaviour behaviour, string eventName)
        {
            if (behaviour == null || behaviour.IsReleased || string.IsNullOrEmpty(eventName)) return;
            if (!_behaviourTopics.TryGetValue(behaviour, out HashSet<string>? topics))
            {
                topics = new HashSet<string>(StringComparer.Ordinal);
                _behaviourTopics[behaviour] = topics;
            }
            if (!topics.Add(eventName)) return;

            if (!_rilsSubscribers.TryGetValue(eventName, out List<RilsBehaviour>? list))
            {
                list = new List<RilsBehaviour>(4);
                _rilsSubscribers[eventName] = list;
            }
            list.Add(behaviour);
        }

        internal void UnsubscribeBehaviour(RilsBehaviour behaviour, string eventName)
        {
            if (behaviour == null || string.IsNullOrEmpty(eventName)) return;
            if (_behaviourTopics.TryGetValue(behaviour, out HashSet<string>? topics))
            {
                if (!topics.Remove(eventName)) return;
                if (topics.Count == 0)
                {
                    _behaviourTopics.Remove(behaviour);
                }
            }
            if (_rilsSubscribers.TryGetValue(eventName, out List<RilsBehaviour>? list))
            {
                list.Remove(behaviour);
                if (list.Count == 0)
                {
                    _rilsSubscribers.Remove(eventName);
                }
            }
        }

        internal void UnsubscribeBehaviour(RilsBehaviour behaviour)
        {
            if (behaviour == null) return;
            if (!_behaviourTopics.TryGetValue(behaviour, out HashSet<string>? topics))
            {
                return;
            }
            foreach (string topic in topics)
            {
                if (_rilsSubscribers.TryGetValue(topic, out List<RilsBehaviour>? list))
                {
                    list.Remove(behaviour);
                    if (list.Count == 0)
                    {
                        _rilsSubscribers.Remove(topic);
                    }
                }
            }
            _behaviourTopics.Remove(behaviour);
        }

        internal void SubscribeManaged(string name, Action handler) => AddManaged(_managedUnit, name, handler);
        internal void UnsubscribeManaged(string name, Action handler) => RemoveManaged(_managedUnit, name, handler);
        internal void SubscribeManagedI32(string name, Action<int> handler) => AddManaged(_managedI32, name, handler);
        internal void UnsubscribeManagedI32(string name, Action<int> handler) => RemoveManaged(_managedI32, name, handler);
        internal void SubscribeManagedF32(string name, Action<float> handler) => AddManaged(_managedF32, name, handler);
        internal void UnsubscribeManagedF32(string name, Action<float> handler) => RemoveManaged(_managedF32, name, handler);
        internal void SubscribeManagedBool(string name, Action<bool> handler) => AddManaged(_managedBool, name, handler);
        internal void UnsubscribeManagedBool(string name, Action<bool> handler) => RemoveManaged(_managedBool, name, handler);
        internal void SubscribeManagedStr(string name, Action<string> handler) => AddManaged(_managedStr, name, handler);
        internal void UnsubscribeManagedStr(string name, Action<string> handler) => RemoveManaged(_managedStr, name, handler);
        internal void SubscribeManagedVec3(string name, Action<Vector3> handler) => AddManaged(_managedVec3, name, handler);
        internal void UnsubscribeManagedVec3(string name, Action<Vector3> handler) => RemoveManaged(_managedVec3, name, handler);
        internal void SubscribeManagedObject(string name, Action<GameObject> handler) => AddManaged(_managedObject, name, handler);
        internal void UnsubscribeManagedObject(string name, Action<GameObject> handler) => RemoveManaged(_managedObject, name, handler);

        internal void Emit(string eventName)
        {
            if (string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                DispatchToSubscribers(eventName, b => DispatchUnit(b, eventName));
                InvokeManaged(_managedUnit, eventName, h => h());
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void EmitI32(string eventName, int value)
        {
            if (string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(value);
                DispatchToSubscribers(eventName, b => DispatchPayload(b, eventName, b.Methods!.OnEventI32, payload, "on_event_i32"));
                InvokeManaged(_managedI32, eventName, h => h(value));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void EmitF32(string eventName, float value)
        {
            if (string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(value);
                DispatchToSubscribers(eventName, b => DispatchPayload(b, eventName, b.Methods!.OnEventF32, payload, "on_event_f32"));
                InvokeManaged(_managedF32, eventName, h => h(value));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void EmitBool(string eventName, bool value)
        {
            if (string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(value);
                DispatchToSubscribers(eventName, b => DispatchPayload(b, eventName, b.Methods!.OnEventBool, payload, "on_event_bool"));
                InvokeManaged(_managedBool, eventName, h => h(value));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void EmitStr(string eventName, string value)
        {
            if (string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.FromStrRef(value);
                DispatchToSubscribers(eventName, b => DispatchPayload(b, eventName, b.Methods!.OnEventStr, payload, "on_event_str"));
                InvokeManaged(_managedStr, eventName, h => h(value));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void EmitVec3(string eventName, Vector3 value)
        {
            if (string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(RilsInlineValue.FromF32(value.x, value.y, value.z));
                DispatchToSubscribers(eventName, b => DispatchPayload(b, eventName, b.Methods!.OnEventVec3, payload, "on_event_vec3"));
                InvokeManaged(_managedVec3, eventName, h => h(value));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void EmitObject(string eventName, GameObject value)
        {
            if (string.IsNullOrEmpty(eventName) || value == null || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(_runtime.AcquireObjectHandle(value));
                DispatchToSubscribers(eventName, b => DispatchPayload(b, eventName, b.Methods!.OnEventObject, payload, "on_event_object"));
                InvokeManaged(_managedObject, eventName, h => h(value));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void Send(GameObject target, string eventName)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                DispatchToGameObject(target, b => DispatchUnit(b, eventName));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void SendI32(GameObject target, string eventName, int value)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(value);
                DispatchToGameObject(target, b => DispatchPayload(b, eventName, b.Methods!.OnEventI32, payload, "on_event_i32"));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void SendF32(GameObject target, string eventName, float value)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(value);
                DispatchToGameObject(target, b => DispatchPayload(b, eventName, b.Methods!.OnEventF32, payload, "on_event_f32"));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void SendBool(GameObject target, string eventName, bool value)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(value);
                DispatchToGameObject(target, b => DispatchPayload(b, eventName, b.Methods!.OnEventBool, payload, "on_event_bool"));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void SendStr(GameObject target, string eventName, string value)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.FromStrRef(value);
                DispatchToGameObject(target, b => DispatchPayload(b, eventName, b.Methods!.OnEventStr, payload, "on_event_str"));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void SendVec3(GameObject target, string eventName, Vector3 value)
        {
            if (target == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(RilsInlineValue.FromF32(value.x, value.y, value.z));
                DispatchToGameObject(target, b => DispatchPayload(b, eventName, b.Methods!.OnEventVec3, payload, "on_event_vec3"));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void SendObject(GameObject target, string eventName, GameObject value)
        {
            if (target == null || value == null || string.IsNullOrEmpty(eventName) || !TryEnterDispatch(eventName)) return;
            try
            {
                RilsValue payload = RilsValue.From(_runtime.AcquireObjectHandle(value));
                DispatchToGameObject(target, b => DispatchPayload(b, eventName, b.Methods!.OnEventObject, payload, "on_event_object"));
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        internal void Clear()
        {
            _rilsSubscribers.Clear();
            _behaviourTopics.Clear();
            _managedUnit.Clear();
            _managedI32.Clear();
            _managedF32.Clear();
            _managedBool.Clear();
            _managedStr.Clear();
            _managedVec3.Clear();
            _managedObject.Clear();
            _dispatchDepth = 0;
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

        private void DispatchToSubscribers(string eventName, Action<RilsBehaviour> invoker)
        {
            if (!_rilsSubscribers.TryGetValue(eventName, out List<RilsBehaviour>? list) || list.Count == 0)
            {
                return;
            }
            RilsBehaviour[] snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                RilsBehaviour b = snapshot[i];
                if (b == null || b.IsReleased || !b.isActiveAndEnabled || !b.HasLiveState || b.Methods == null)
                {
                    continue;
                }
                invoker(b);
            }
        }

        private void DispatchToGameObject(GameObject target, Action<RilsBehaviour> invoker)
        {
            RilsBehaviour[] behaviours = target.GetComponents<RilsBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                RilsBehaviour b = behaviours[i];
                if (b == null || b.IsReleased || !b.isActiveAndEnabled)
                {
                    continue;
                }
                if (!b.EnsureStateCreated() || b.Methods == null || !b.Methods.HasAnyEventHook)
                {
                    continue;
                }
                invoker(b);
            }
        }

        private void DispatchUnit(RilsBehaviour behaviour, string eventName)
        {
            if (behaviour.Methods == null || !behaviour.Methods.OnEvent.IsValid || behaviour.Program == null || behaviour.State == null)
            {
                return;
            }
            behaviour.Program.InvokeEvent2(
                _runtime.Output,
                _runtime,
                behaviour,
                behaviour.State,
                behaviour.Methods.OnEvent,
                behaviour.SelfValue,
                RilsValue.FromStrRef(eventName),
                "on_event");
        }

        private void DispatchPayload(
            RilsBehaviour behaviour,
            string eventName,
            RilsTraitMethodHandle method,
            RilsValue payload,
            string methodLabel)
        {
            if (!method.IsValid || behaviour.Program == null || behaviour.State == null)
            {
                return;
            }
            behaviour.Program.InvokeEvent3(
                _runtime.Output,
                _runtime,
                behaviour,
                behaviour.State,
                method,
                behaviour.SelfValue,
                RilsValue.FromStrRef(eventName),
                payload,
                methodLabel);
        }

        private static void AddManaged<T>(Dictionary<string, List<T>> table, string name, T handler)
            where T : Delegate
        {
            if (!table.TryGetValue(name, out List<T>? list))
            {
                list = new List<T>(2);
                table[name] = list;
            }
            if (!list.Contains(handler))
            {
                list.Add(handler);
            }
        }

        private static void RemoveManaged<T>(Dictionary<string, List<T>> table, string name, T handler)
            where T : Delegate
        {
            if (table.TryGetValue(name, out List<T>? list))
            {
                list.Remove(handler);
                if (list.Count == 0)
                {
                    table.Remove(name);
                }
            }
        }

        private static void InvokeManaged<T>(Dictionary<string, List<T>> table, string name, Action<T> call)
            where T : Delegate
        {
            if (!table.TryGetValue(name, out List<T>? list) || list.Count == 0) return;
            T[] snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    call(snapshot[i]);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }
    }
}
