#nullable enable
using System;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    /// Built-in host bindings backing `rils_for_unity::behaviour::*` (`BehaviourRef<T>` lookup,
    /// validity & GameObject queries) and `rils_for_unity::events::*` (cross-crate event bus
    /// and GameObject-targeted message bus).
    internal sealed class UnityBehaviourInteropBindings : IRilsGeneratedBindingProvider
    {
        internal const string CatalogId = "rils.unity.interop";
        internal const string Capability = "unity.interop";

        private static readonly RilsHostTypeDescriptor[] ManifestTypes =
        {
            new RilsHostTypeDescriptor("unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::GameObject", "unity_engine::Object"),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Vector3",
                RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32)),
        };

        private static readonly RilsHostParameter UnitParam = new RilsHostParameter(RilsValueTag.Unit);
        private static readonly RilsHostParameter BoolParam = new RilsHostParameter(RilsValueTag.Bool);
        private static readonly RilsHostParameter I32Param = new RilsHostParameter(RilsValueTag.I32);
        private static readonly RilsHostParameter F32Param = new RilsHostParameter(RilsValueTag.F32);
        private static readonly RilsHostParameter U64Param = new RilsHostParameter(RilsValueTag.U64);
        private static readonly RilsHostParameter StrRefParam = new RilsHostParameter(RilsValueTag.StrRef);
        private static readonly RilsHostParameter GameObjectParam =
            RilsHostParameter.NamedHandle("unity_engine::GameObject");
        private static readonly RilsHostParameter OptionGameObjectParam =
            RilsHostParameter.NamedHandle("Option<unity_engine::GameObject>");
        private static readonly RilsHostParameter Vector3Param =
            RilsHostParameter.NamedValue("unity_engine::Vector3");

        private static readonly RilsHostFunctionDescriptor FindBehaviourDesc = MakeDesc(
            "RilsForUnity.Interop:find_behaviour(GameObject,&str)",
            "unity_interop::find_behaviour",
            U64Param,
            new[] { GameObjectParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor FindBehaviourInChildrenDesc = MakeDesc(
            "RilsForUnity.Interop:find_behaviour_in_children(GameObject,&str,bool)",
            "unity_interop::find_behaviour_in_children",
            U64Param,
            new[] { GameObjectParam, StrRefParam, BoolParam });

        private static readonly RilsHostFunctionDescriptor FindBehaviourInParentDesc = MakeDesc(
            "RilsForUnity.Interop:find_behaviour_in_parent(GameObject,&str,bool)",
            "unity_interop::find_behaviour_in_parent",
            U64Param,
            new[] { GameObjectParam, StrRefParam, BoolParam });

        private static readonly RilsHostFunctionDescriptor IsBehaviourValidDesc = MakeDesc(
            "RilsForUnity.Interop:is_behaviour_valid(u64)",
            "unity_interop::is_behaviour_valid",
            BoolParam,
            new[] { U64Param });

        private static readonly RilsHostFunctionDescriptor BehaviourGameObjectDesc = MakeDesc(
            "RilsForUnity.Interop:behaviour_game_object(u64)",
            "unity_interop::behaviour_game_object",
            OptionGameObjectParam,
            new[] { U64Param });

        private static readonly RilsHostFunctionDescriptor EventSubscribeDesc = MakeDesc(
            "RilsForUnity.Interop:event_subscribe(GameObject,&str)",
            "unity_interop::event_subscribe",
            UnitParam,
            new[] { GameObjectParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventUnsubscribeDesc = MakeDesc(
            "RilsForUnity.Interop:event_unsubscribe(GameObject,&str)",
            "unity_interop::event_unsubscribe",
            UnitParam,
            new[] { GameObjectParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventUnsubscribeAllDesc = MakeDesc(
            "RilsForUnity.Interop:event_unsubscribe_all(GameObject)",
            "unity_interop::event_unsubscribe_all",
            UnitParam,
            new[] { GameObjectParam });

        private static readonly RilsHostFunctionDescriptor EventSubscribeTypedDesc = MakeDesc(
            "RilsForUnity.Interop:event_subscribe_typed(GameObject,&str)",
            "unity_interop::event_subscribe_typed",
            UnitParam,
            new[] { GameObjectParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventUnsubscribeTypedDesc = MakeDesc(
            "RilsForUnity.Interop:event_unsubscribe_typed(GameObject,&str)",
            "unity_interop::event_unsubscribe_typed",
            UnitParam,
            new[] { GameObjectParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventEmitTypedDesc = MakeDesc(
            "RilsForUnity.Interop:event_emit_typed(&str,u64)",
            "unity_interop::event_emit_typed",
            UnitParam,
            new[] { StrRefParam, U64Param });

        private static readonly RilsHostFunctionDescriptor EventSendTypedDesc = MakeDesc(
            "RilsForUnity.Interop:event_send_typed(GameObject,&str,u64)",
            "unity_interop::event_send_typed",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, U64Param });

        private static readonly RilsHostFunctionDescriptor EventEmitDesc = MakeDesc(
            "RilsForUnity.Interop:event_emit(&str)",
            "unity_interop::event_emit",
            UnitParam,
            new[] { StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventEmitI32Desc = MakeDesc(
            "RilsForUnity.Interop:event_emit_i32(&str,i32)",
            "unity_interop::event_emit_i32",
            UnitParam,
            new[] { StrRefParam, I32Param });

        private static readonly RilsHostFunctionDescriptor EventEmitF32Desc = MakeDesc(
            "RilsForUnity.Interop:event_emit_f32(&str,f32)",
            "unity_interop::event_emit_f32",
            UnitParam,
            new[] { StrRefParam, F32Param });

        private static readonly RilsHostFunctionDescriptor EventEmitBoolDesc = MakeDesc(
            "RilsForUnity.Interop:event_emit_bool(&str,bool)",
            "unity_interop::event_emit_bool",
            UnitParam,
            new[] { StrRefParam, BoolParam });

        private static readonly RilsHostFunctionDescriptor EventEmitStrDesc = MakeDesc(
            "RilsForUnity.Interop:event_emit_str(&str,&str)",
            "unity_interop::event_emit_str",
            UnitParam,
            new[] { StrRefParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventEmitVec3Desc = MakeDesc(
            "RilsForUnity.Interop:event_emit_vec3(&str,Vector3)",
            "unity_interop::event_emit_vec3",
            UnitParam,
            new[] { StrRefParam, Vector3Param });

        private static readonly RilsHostFunctionDescriptor EventEmitObjectDesc = MakeDesc(
            "RilsForUnity.Interop:event_emit_object(&str,GameObject)",
            "unity_interop::event_emit_object",
            UnitParam,
            new[] { StrRefParam, GameObjectParam });

        private static readonly RilsHostFunctionDescriptor EventSendDesc = MakeDesc(
            "RilsForUnity.Interop:event_send(GameObject,&str)",
            "unity_interop::event_send",
            UnitParam,
            new[] { GameObjectParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventSendI32Desc = MakeDesc(
            "RilsForUnity.Interop:event_send_i32(GameObject,&str,i32)",
            "unity_interop::event_send_i32",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, I32Param });

        private static readonly RilsHostFunctionDescriptor EventSendF32Desc = MakeDesc(
            "RilsForUnity.Interop:event_send_f32(GameObject,&str,f32)",
            "unity_interop::event_send_f32",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, F32Param });

        private static readonly RilsHostFunctionDescriptor EventSendBoolDesc = MakeDesc(
            "RilsForUnity.Interop:event_send_bool(GameObject,&str,bool)",
            "unity_interop::event_send_bool",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, BoolParam });

        private static readonly RilsHostFunctionDescriptor EventSendStrDesc = MakeDesc(
            "RilsForUnity.Interop:event_send_str(GameObject,&str,&str)",
            "unity_interop::event_send_str",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, StrRefParam });

        private static readonly RilsHostFunctionDescriptor EventSendVec3Desc = MakeDesc(
            "RilsForUnity.Interop:event_send_vec3(GameObject,&str,Vector3)",
            "unity_interop::event_send_vec3",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, Vector3Param });

        private static readonly RilsHostFunctionDescriptor EventSendObjectDesc = MakeDesc(
            "RilsForUnity.Interop:event_send_object(GameObject,&str,GameObject)",
            "unity_interop::event_send_object",
            UnitParam,
            new[] { GameObjectParam, StrRefParam, GameObjectParam });

        private static readonly RilsHostFunctionDescriptor[] AllFunctions =
        {
            FindBehaviourDesc,
            FindBehaviourInChildrenDesc,
            FindBehaviourInParentDesc,
            IsBehaviourValidDesc,
            BehaviourGameObjectDesc,
            EventSubscribeDesc,
            EventUnsubscribeDesc,
            EventUnsubscribeAllDesc,
            EventSubscribeTypedDesc,
            EventUnsubscribeTypedDesc,
            EventEmitTypedDesc,
            EventSendTypedDesc,
            EventEmitDesc,
            EventEmitI32Desc,
            EventEmitF32Desc,
            EventEmitBoolDesc,
            EventEmitStrDesc,
            EventEmitVec3Desc,
            EventEmitObjectDesc,
            EventSendDesc,
            EventSendI32Desc,
            EventSendF32Desc,
            EventSendBoolDesc,
            EventSendStrDesc,
            EventSendVec3Desc,
            EventSendObjectDesc,
        };

        private static byte[]? _cachedManifest;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InstallStatic() =>
            UnityGeneratedBindingRegistry.InstallWithManifest(
                CatalogId,
                RegisterAll,
                AllowCapabilities,
                BuildManifest);

        public void Install() => InstallStatic();

        private static byte[] BuildManifest() =>
            _cachedManifest ??= RilsHostManifestBuilder.Build(ManifestTypes, AllFunctions);

        private static void AllowCapabilities(RilsHostRegistry registry) =>
            registry.AllowCapability(Capability);

        private static void RegisterAll(RilsHostRegistry registry, UnityObjectHandleTable handles)
        {
            foreach (RilsHostTypeDescriptor type in ManifestTypes)
            {
                registry.Register(type);
            }

            registry.Register(RilsHostFunction.FromRaw(FindBehaviourDesc, arguments =>
            {
                GameObject go = ResolveGameObject(handles, arguments[0]);
                string typeName = arguments[1].AsStrRef();
                return RilsRawValue.From(FindMatchingBehaviourHandle(go.GetComponents<RilsBehaviour>(), typeName));
            }));

            registry.Register(RilsHostFunction.FromRaw(FindBehaviourInChildrenDesc, arguments =>
            {
                GameObject go = ResolveGameObject(handles, arguments[0]);
                string typeName = arguments[1].AsStrRef();
                bool includeInactive = arguments[2].AsBool();
                return RilsRawValue.From(
                    FindMatchingBehaviourHandle(go.GetComponentsInChildren<RilsBehaviour>(includeInactive), typeName));
            }));

            registry.Register(RilsHostFunction.FromRaw(FindBehaviourInParentDesc, arguments =>
            {
                GameObject go = ResolveGameObject(handles, arguments[0]);
                string typeName = arguments[1].AsStrRef();
                bool includeInactive = arguments[2].AsBool();
                return RilsRawValue.From(
                    FindMatchingBehaviourHandle(go.GetComponentsInParent<RilsBehaviour>(includeInactive), typeName));
            }));

            registry.Register(RilsHostFunction.FromRaw(IsBehaviourValidDesc, arguments =>
            {
                ulong handle = arguments[0].AsU64();
                RilsUnityRuntime? rt = RilsUnityRuntime.Current;
                bool valid = handle != 0UL
                    && rt != null
                    && rt.TryGetBehaviourByHandle(handle, out RilsBehaviour? behaviour)
                    && behaviour != null
                    && behaviour.HasLiveState;
                return RilsRawValue.From(valid);
            }));

            registry.Register(RilsHostFunction.FromRaw(BehaviourGameObjectDesc, arguments =>
            {
                ulong handle = arguments[0].AsU64();
                RilsUnityRuntime? rt = RilsUnityRuntime.Current;
                if (handle != 0UL
                    && rt != null
                    && rt.TryGetBehaviourByHandle(handle, out RilsBehaviour? behaviour)
                    && behaviour != null
                    && behaviour.HasLiveState
                    && behaviour.gameObject != null)
                {
                    return RilsRawValue.From(handles.Acquire(behaviour.gameObject));
                }
                return RilsRawValue.NullHandle;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSubscribeDesc, arguments =>
            {
                GameObject host = ResolveGameObject(handles, arguments[0]);
                string name = arguments[1].AsStrRef();
                RilsUnityRuntime.Current?.EventBus.SubscribeHost(host, name);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventUnsubscribeDesc, arguments =>
            {
                GameObject host = ResolveGameObject(handles, arguments[0]);
                string name = arguments[1].AsStrRef();
                RilsUnityRuntime.Current?.EventBus.UnsubscribeHost(host, name);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventUnsubscribeAllDesc, arguments =>
            {
                GameObject host = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.UnsubscribeAllForHost(host);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSubscribeTypedDesc, arguments =>
            {
                GameObject host = ResolveGameObject(handles, arguments[0]);
                string eventTypeName = arguments[1].AsStrRef();
                RilsUnityRuntime.Current?.EventBus.SubscribeTypedHost(host, eventTypeName);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventUnsubscribeTypedDesc, arguments =>
            {
                GameObject host = ResolveGameObject(handles, arguments[0]);
                string eventTypeName = arguments[1].AsStrRef();
                RilsUnityRuntime.Current?.EventBus.UnsubscribeTypedHost(host, eventTypeName);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitTypedDesc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitTypedFromRils(arguments[0], arguments[1].AsU64());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendTypedDesc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendTypedFromRils(target, arguments[1], arguments[2].AsU64());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitDesc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitFromRils(arguments[0]);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitI32Desc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitI32FromRils(arguments[0], arguments[1].AsI32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitF32Desc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitF32FromRils(arguments[0], arguments[1].AsF32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitBoolDesc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitBoolFromRils(arguments[0], arguments[1].AsBool());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitStrDesc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitStrFromRils(arguments[0], arguments[1]);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitVec3Desc, arguments =>
            {
                RilsUnityRuntime.Current?.EventBus.EmitVec3FromRils(arguments[0], arguments[1]);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventEmitObjectDesc, arguments =>
            {
                GameObject obj = ResolveGameObject(handles, arguments[1]);
                RilsUnityRuntime.Current?.EventBus.EmitObjectFromRils(arguments[0], arguments[1], obj);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendDesc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendFromRils(target, arguments[1]);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendI32Desc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendI32FromRils(target, arguments[1], arguments[2].AsI32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendF32Desc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendF32FromRils(target, arguments[1], arguments[2].AsF32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendBoolDesc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendBoolFromRils(target, arguments[1], arguments[2].AsBool());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendStrDesc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendStrFromRils(target, arguments[1], arguments[2]);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendVec3Desc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendVec3FromRils(target, arguments[1], arguments[2]);
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(EventSendObjectDesc, arguments =>
            {
                GameObject target = ResolveGameObject(handles, arguments[0]);
                RilsUnityRuntime.Current?.EventBus.SendObjectFromRils(target, arguments[1], arguments[2]);
                return RilsRawValue.Unit;
            }));
        }

        private static ulong FindMatchingBehaviourHandle(RilsBehaviour[] behaviours, string typeName)
        {
            if (behaviours == null || behaviours.Length == 0 || string.IsNullOrEmpty(typeName))
            {
                return 0UL;
            }
            for (int i = 0; i < behaviours.Length; i++)
            {
                RilsBehaviour b = behaviours[i];
                if (b == null || b.Entry == null) continue;
                if (!b.Entry.MatchesTypeName(typeName)) continue;
                if (b.EnsureStateCreated())
                {
                    return b.StateHandle;
                }
            }
            return 0UL;
        }

        private static RilsHostFunctionDescriptor MakeDesc(
            string canonicalName,
            string rilsName,
            RilsHostParameter returnParam,
            RilsHostParameter[] parameters) =>
            new RilsHostFunctionDescriptor(
                RilsHostStableId.FromCanonicalName(canonicalName),
                rilsName,
                Capability,
                returnParam,
                parameters,
                receiver: RilsHostReceiver.None,
                managedMemberName: canonicalName);

        private static GameObject ResolveGameObject(UnityObjectHandleTable handles, RilsRawValue value)
        {
            if (!handles.TryResolve(value.AsHostHandle(handles.SessionId), out GameObject? target))
            {
                throw new InvalidOperationException(
                    "Rils host handle does not reference a live UnityEngine.GameObject.");
            }
            return target!;
        }
    }
}
