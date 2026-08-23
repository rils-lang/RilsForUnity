#nullable enable
using System;
using Rils.CSharp;
using UnityEngine;

namespace RilsForUnity
{
    /// Defines the first typed UnityEngine object modules. Logical object types
    /// use HostHandle transport in manifest v4 while retaining their nominal
    /// type and inheritance in the compiler and Analyzer.
    public static class UnityObjectHostBindings
    {
        private static readonly RilsHostParameter ObjectType =
            RilsHostParameter.NamedHandle("unity_engine::Object");
        private static readonly RilsHostParameter GameObjectType =
            RilsHostParameter.NamedHandle("unity_engine::GameObject");
        private static readonly RilsHostParameter ComponentType =
            RilsHostParameter.NamedHandle("unity_engine::Component");
        private static readonly RilsHostParameter BehaviourType =
            RilsHostParameter.NamedHandle("unity_engine::Behaviour");
        private static readonly RilsHostParameter TransformType =
            RilsHostParameter.NamedHandle("unity_engine::Transform");
        private static readonly RilsHostParameter Vector3Type =
            RilsHostParameter.NamedValue("unity_engine::Vector3");

        /// Retained for host applications that registered the prototype object
        /// bindings directly. New hosts should register the complete catalog.
        public static void Register(
            RilsHostRegistry registry,
            UnityObjectHandleTable handles)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (handles == null) throw new ArgumentNullException(nameof(handles));
            UnityHostBindingModule[] modules = CreateModules();
            for (int index = 0; index < modules.Length; index++)
            {
                modules[index].Register(registry, handles);
            }
        }

        internal static UnityHostBindingModule[] CreateModules()
        {
            return new[]
            {
                CreateObjectModule(),
                CreateGameObjectModule(),
                CreateComponentModule(),
                CreateBehaviourModule(),
                CreateTransformModule(),
            };
        }

        private static UnityHostBindingModule CreateObjectModule()
        {
            const string capability = "unity_engine.object";
            return new UnityHostBindingModule(
                "unity_engine::object",
                UnityEngineHostTypes.All,
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Object.op_Implicit(UnityEngine.Object):System.Boolean",
                    "unity_engine::object::is_valid",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    new[] { ObjectType },
                    (handles, arguments) =>
                    {
                        RilsObjectHandle handle = arguments[0].AsHostHandle(handles.SessionId);
                        return RilsValue.From(handles.TryResolve<UnityEngine.Object>(handle, out _));
                    },
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Object.GetInstanceID():System.Int32",
                    "unity_engine::object::instance_id",
                    capability,
                    new RilsHostParameter(RilsValueTag.I64),
                    new[] { ObjectType },
                    (handles, arguments) =>
                    {
                        UnityEngine.Object target = Resolve<UnityEngine.Object>(handles, arguments[0]);
                        return RilsValue.From((long)target.GetInstanceID());
                    },
                    RilsHostReceiver.RefSelf));
        }

        private static UnityHostBindingModule CreateGameObjectModule()
        {
            const string capability = "unity_engine.game_object";
            return new UnityHostBindingModule(
                "unity_engine::game_object",
                UnityEngineHostTypes.All,
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.get_activeSelf():System.Boolean",
                    "unity_engine::game_object::active_self",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    new[] { GameObjectType },
                    (handles, arguments) => RilsValue.From(
                        Resolve<GameObject>(handles, arguments[0]).activeSelf),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.get_activeInHierarchy():System.Boolean",
                    "unity_engine::game_object::active_in_hierarchy",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    new[] { GameObjectType },
                    (handles, arguments) => RilsValue.From(
                        Resolve<GameObject>(handles, arguments[0]).activeInHierarchy),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.SetActive(System.Boolean):System.Void",
                    "unity_engine::game_object::set_active",
                    capability,
                    new RilsHostParameter(RilsValueTag.Unit),
                    new[] { GameObjectType, new RilsHostParameter(RilsValueTag.Bool) },
                    (handles, arguments) =>
                    {
                        Resolve<GameObject>(handles, arguments[0]).SetActive(arguments[1].AsBool());
                        return RilsValue.Unit;
                    },
                    RilsHostReceiver.RefMutSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.get_transform():UnityEngine.Transform",
                    "unity_engine::game_object::transform",
                    capability,
                    TransformType,
                    new[] { GameObjectType },
                    (handles, arguments) => RilsValue.From(
                        handles.Acquire(Resolve<GameObject>(handles, arguments[0]).transform)),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.get_layer():System.Int32",
                    "unity_engine::game_object::layer",
                    capability,
                    new RilsHostParameter(RilsValueTag.I32),
                    new[] { GameObjectType },
                    (handles, arguments) => RilsValue.From(
                        Resolve<GameObject>(handles, arguments[0]).layer),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.set_layer(System.Int32):System.Void",
                    "unity_engine::game_object::set_layer",
                    capability,
                    new RilsHostParameter(RilsValueTag.Unit),
                    new[] { GameObjectType, new RilsHostParameter(RilsValueTag.I32) },
                    (handles, arguments) =>
                    {
                        Resolve<GameObject>(handles, arguments[0]).layer = arguments[1].AsI32();
                        return RilsValue.Unit;
                    },
                    RilsHostReceiver.RefMutSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.get_isStatic():System.Boolean",
                    "unity_engine::game_object::is_static",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    new[] { GameObjectType },
                    (handles, arguments) => RilsValue.From(
                        Resolve<GameObject>(handles, arguments[0]).isStatic),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.GameObject.set_isStatic(System.Boolean):System.Void",
                    "unity_engine::game_object::set_static",
                    capability,
                    new RilsHostParameter(RilsValueTag.Unit),
                    new[] { GameObjectType, new RilsHostParameter(RilsValueTag.Bool) },
                    (handles, arguments) =>
                    {
                        Resolve<GameObject>(handles, arguments[0]).isStatic = arguments[1].AsBool();
                        return RilsValue.Unit;
                    },
                    RilsHostReceiver.RefMutSelf));
        }

        private static UnityHostBindingModule CreateComponentModule()
        {
            const string capability = "unity_engine.component";
            return new UnityHostBindingModule(
                "unity_engine::component",
                UnityEngineHostTypes.All,
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Component.get_gameObject():UnityEngine.GameObject",
                    "unity_engine::component::game_object",
                    capability,
                    GameObjectType,
                    new[] { ComponentType },
                    (handles, arguments) => RilsValue.From(
                        handles.Acquire(Resolve<Component>(handles, arguments[0]).gameObject)),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Component.get_transform():UnityEngine.Transform",
                    "unity_engine::component::transform",
                    capability,
                    TransformType,
                    new[] { ComponentType },
                    (handles, arguments) => RilsValue.From(
                        handles.Acquire(Resolve<Component>(handles, arguments[0]).transform)),
                    RilsHostReceiver.RefSelf));
        }

        private static UnityHostBindingModule CreateBehaviourModule()
        {
            const string capability = "unity_engine.behaviour";
            return new UnityHostBindingModule(
                "unity_engine::behaviour",
                UnityEngineHostTypes.All,
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Behaviour.get_enabled():System.Boolean",
                    "unity_engine::behaviour::enabled",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    new[] { BehaviourType },
                    (handles, arguments) => RilsValue.From(
                        Resolve<Behaviour>(handles, arguments[0]).enabled),
                    RilsHostReceiver.RefSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Behaviour.set_enabled(System.Boolean):System.Void",
                    "unity_engine::behaviour::set_enabled",
                    capability,
                    new RilsHostParameter(RilsValueTag.Unit),
                    new[] { BehaviourType, new RilsHostParameter(RilsValueTag.Bool) },
                    (handles, arguments) =>
                    {
                        Resolve<Behaviour>(handles, arguments[0]).enabled = arguments[1].AsBool();
                        return RilsValue.Unit;
                    },
                    RilsHostReceiver.RefMutSelf),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Behaviour.get_isActiveAndEnabled():System.Boolean",
                    "unity_engine::behaviour::is_active_and_enabled",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    new[] { BehaviourType },
                    (handles, arguments) => RilsValue.From(
                        Resolve<Behaviour>(handles, arguments[0]).isActiveAndEnabled),
                    RilsHostReceiver.RefSelf));
        }

        private static UnityHostBindingModule CreateTransformModule()
        {
            return new UnityHostBindingModule(
                "unity_engine::transform",
                UnityEngineHostTypes.All,
                TransformVector("position", "position", target => target.position),
                TransformCoordinate("position", "position", target => target.position, "x", value => value.x),
                TransformCoordinate("position", "position", target => target.position, "y", value => value.y),
                TransformCoordinate("position", "position", target => target.position, "z", value => value.z),
                SetTransformVector("position", "position", (target, value) => target.position = value),
                TransformVector(
                    "localPosition", "local_position", target => target.localPosition),
                TransformCoordinate(
                    "localPosition", "local_position", target => target.localPosition, "x", value => value.x),
                TransformCoordinate(
                    "localPosition", "local_position", target => target.localPosition, "y", value => value.y),
                TransformCoordinate(
                    "localPosition", "local_position", target => target.localPosition, "z", value => value.z),
                SetTransformVector(
                    "localPosition",
                    "local_position",
                    (target, value) => target.localPosition = value),
                TransformVector("localScale", "local_scale", target => target.localScale),
                TransformCoordinate(
                    "localScale", "local_scale", target => target.localScale, "x", value => value.x),
                TransformCoordinate(
                    "localScale", "local_scale", target => target.localScale, "y", value => value.y),
                TransformCoordinate(
                    "localScale", "local_scale", target => target.localScale, "z", value => value.z),
                SetTransformVector(
                    "localScale",
                    "local_scale",
                    (target, value) => target.localScale = value),
                TransformVector("eulerAngles", "euler_angles", target => target.eulerAngles),
                TransformCoordinate(
                    "eulerAngles", "euler_angles", target => target.eulerAngles, "x", value => value.x),
                TransformCoordinate(
                    "eulerAngles", "euler_angles", target => target.eulerAngles, "y", value => value.y),
                TransformCoordinate(
                    "eulerAngles", "euler_angles", target => target.eulerAngles, "z", value => value.z),
                SetTransformVector(
                    "eulerAngles",
                    "euler_angles",
                    (target, value) => target.eulerAngles = value));
        }

        private static UnityHostFunctionBinding TransformVector(
            string managedProperty,
            string rilsProperty,
            Func<Transform, Vector3> getter)
        {
            return new UnityHostFunctionBinding(
                $"UnityEngine.CoreModule:UnityEngine.Transform.get_{managedProperty}():UnityEngine.Vector3",
                $"unity_engine::transform::{rilsProperty}",
                "unity_engine.transform",
                Vector3Type,
                new[] { TransformType },
                (handles, arguments) => UnityEngineValueTransport.From(
                    getter(Resolve<Transform>(handles, arguments[0]))),
                RilsHostReceiver.RefSelf);
        }

        private static UnityHostFunctionBinding TransformCoordinate(
            string managedProperty,
            string rilsProperty,
            Func<Transform, Vector3> vectorGetter,
            string coordinate,
            Func<Vector3, float> getter)
        {
            return new UnityHostFunctionBinding(
                $"UnityEngine.CoreModule:UnityEngine.Transform.get_{managedProperty}().{coordinate}:System.Single",
                $"unity_engine::transform::{rilsProperty}_{coordinate}",
                "unity_engine.transform",
                new RilsHostParameter(RilsValueTag.F32),
                new[] { TransformType },
                (handles, arguments) => getter(vectorGetter(
                    Resolve<Transform>(handles, arguments[0]))),
                RilsHostReceiver.RefSelf);
        }

        private static UnityHostFunctionBinding SetTransformVector(
            string managedProperty,
            string rilsProperty,
            Action<Transform, Vector3> setter)
        {
            return new UnityHostFunctionBinding(
                $"UnityEngine.CoreModule:UnityEngine.Transform.set_{managedProperty}(UnityEngine.Vector3):System.Void",
                $"unity_engine::transform::set_{rilsProperty}",
                "unity_engine.transform",
                new RilsHostParameter(RilsValueTag.Unit),
                new[]
                {
                    TransformType,
                    Vector3Type,
                },
                (handles, arguments) =>
                {
                    setter(
                        Resolve<Transform>(handles, arguments[0]),
                        UnityEngineValueTransport.AsVector3(arguments[1]));
                    return RilsValue.Unit;
                },
                RilsHostReceiver.RefMutSelf);
        }

        private static T Resolve<T>(
            UnityObjectHandleTable handles,
            RilsValue value)
            where T : UnityEngine.Object
        {
            RilsObjectHandle handle = value.AsHostHandle(handles.SessionId);
            if (handles.TryResolve<T>(handle, out T? target)) return target!;
            throw new RilsHostException(new RilsHostError(
                RilsHostErrorCode.ObjectDestroyed,
                $"The Unity {typeof(T).Name} handle is no longer valid."));
        }
    }
}
