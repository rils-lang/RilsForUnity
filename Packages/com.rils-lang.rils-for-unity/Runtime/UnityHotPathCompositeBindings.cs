#nullable enable
using System;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    /// Built-in zero-GC composite helpers on `unity_engine::GameObject` and
    /// `unity_engine::Transform` that collapse multi-call transform read/modify/write
    /// patterns (`host.transform()`, `position()`, `set_position(...)`) into a single
    /// unmanaged host boundary crossing.
    internal sealed class UnityHotPathCompositeBindings : IRilsGeneratedBindingProvider
    {
        internal const string CatalogId = "rils.unity.hotpath.transform";
        internal const string Capability = "unity.hotpath.transform";

        private static readonly RilsHostTypeDescriptor[] ManifestTypes =
        {
            new RilsHostTypeDescriptor("unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::Component", "unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::GameObject", "unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::Transform", "unity_engine::Component"),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Vector3",
                RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32)),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Quaternion",
                RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32)),
        };

        private static readonly RilsHostParameter GameObjectParam =
            RilsHostParameter.NamedHandle("unity_engine::GameObject");
        private static readonly RilsHostParameter TransformParam =
            RilsHostParameter.NamedHandle("unity_engine::Transform");
        private static readonly RilsHostParameter Vector3Param =
            RilsHostParameter.NamedValue("unity_engine::Vector3");
        private static readonly RilsHostParameter QuaternionParam =
            RilsHostParameter.NamedValue("unity_engine::Quaternion");
        private static readonly RilsHostParameter F32Param = new RilsHostParameter(RilsValueTag.F32);
        private static readonly RilsHostParameter UnitParam = new RilsHostParameter(RilsValueTag.Unit);

        private static readonly RilsHostFunctionDescriptor GameObjectPositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.position [get]",
            "unity_engine::GameObject::position",
            Vector3Param,
            new[] { GameObjectParam });

        private static readonly RilsHostFunctionDescriptor GameObjectSetPositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.set_position(UnityEngine.Vector3)",
            "unity_engine::GameObject::set_position",
            UnitParam,
            new[] { GameObjectParam, Vector3Param });

        private static readonly RilsHostFunctionDescriptor GameObjectSetPositionXyzDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.set_position_xyz(System.Single,System.Single,System.Single)",
            "unity_engine::GameObject::set_position_xyz",
            UnitParam,
            new[] { GameObjectParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor GameObjectMovePositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.move_position(System.Single,System.Single,System.Single)",
            "unity_engine::GameObject::move_position",
            UnitParam,
            new[] { GameObjectParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor GameObjectSetPositionAndRotationDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.set_position_and_rotation(UnityEngine.Vector3,UnityEngine.Quaternion)",
            "unity_engine::GameObject::set_position_and_rotation",
            UnitParam,
            new[] { GameObjectParam, Vector3Param, QuaternionParam });

        private static readonly RilsHostFunctionDescriptor GameObjectLocalPositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.local_position [get]",
            "unity_engine::GameObject::local_position",
            Vector3Param,
            new[] { GameObjectParam });

        private static readonly RilsHostFunctionDescriptor GameObjectSetLocalPositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.set_local_position(UnityEngine.Vector3)",
            "unity_engine::GameObject::set_local_position",
            UnitParam,
            new[] { GameObjectParam, Vector3Param });

        private static readonly RilsHostFunctionDescriptor GameObjectMoveLocalPositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.GameObject.move_local_position(System.Single,System.Single,System.Single)",
            "unity_engine::GameObject::move_local_position",
            UnitParam,
            new[] { GameObjectParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor TransformSetPositionXyzDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.Transform.set_position_xyz(System.Single,System.Single,System.Single)",
            "unity_engine::Transform::set_position_xyz",
            UnitParam,
            new[] { TransformParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor TransformMovePositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.Transform.move_position(System.Single,System.Single,System.Single)",
            "unity_engine::Transform::move_position",
            UnitParam,
            new[] { TransformParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor TransformSetLocalPositionXyzDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.Transform.set_local_position_xyz(System.Single,System.Single,System.Single)",
            "unity_engine::Transform::set_local_position_xyz",
            UnitParam,
            new[] { TransformParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor TransformMoveLocalPositionDesc = MakeDesc(
            "RilsForUnity.HotPath:UnityEngine.Transform.move_local_position(System.Single,System.Single,System.Single)",
            "unity_engine::Transform::move_local_position",
            UnitParam,
            new[] { TransformParam, F32Param, F32Param, F32Param });

        private static readonly RilsHostFunctionDescriptor[] AllFunctions =
        {
            GameObjectPositionDesc,
            GameObjectSetPositionDesc,
            GameObjectSetPositionXyzDesc,
            GameObjectMovePositionDesc,
            GameObjectSetPositionAndRotationDesc,
            GameObjectLocalPositionDesc,
            GameObjectSetLocalPositionDesc,
            GameObjectMoveLocalPositionDesc,
            TransformSetPositionXyzDesc,
            TransformMovePositionDesc,
            TransformSetLocalPositionXyzDesc,
            TransformMoveLocalPositionDesc,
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

            registry.Register(RilsHostFunction.FromRaw(GameObjectPositionDesc, arguments =>
            {
                GameObject go = Resolve<GameObject>(handles, arguments[0]);
                Vector3 pos = go.transform.position;
                return RilsRawValue.FromInlineF32(pos.x, pos.y, pos.z);
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectSetPositionDesc, arguments =>
            {
                GameObject go = Resolve<GameObject>(handles, arguments[0]);
                RilsRawValue v = arguments[1];
                go.transform.position = new Vector3(
                    v.GetInlineF32_0(),
                    v.GetInlineF32_1(),
                    v.GetInlineF32_2());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectSetPositionXyzDesc, arguments =>
            {
                GameObject go = Resolve<GameObject>(handles, arguments[0]);
                go.transform.position = new Vector3(
                    arguments[1].AsF32(),
                    arguments[2].AsF32(),
                    arguments[3].AsF32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectMovePositionDesc, arguments =>
            {
                Transform tr = Resolve<GameObject>(handles, arguments[0]).transform;
                Vector3 pos = tr.position;
                pos.x += arguments[1].AsF32();
                pos.y += arguments[2].AsF32();
                pos.z += arguments[3].AsF32();
                tr.position = pos;
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectSetPositionAndRotationDesc, arguments =>
            {
                GameObject go = Resolve<GameObject>(handles, arguments[0]);
                RilsRawValue p = arguments[1];
                RilsRawValue q = arguments[2];
                go.transform.SetPositionAndRotation(
                    new Vector3(p.GetInlineF32_0(), p.GetInlineF32_1(), p.GetInlineF32_2()),
                    new Quaternion(
                        q.GetInlineF32_0(),
                        q.GetInlineF32_1(),
                        q.GetInlineF32_2(),
                        q.GetInlineF32_3()));
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectLocalPositionDesc, arguments =>
            {
                GameObject go = Resolve<GameObject>(handles, arguments[0]);
                Vector3 pos = go.transform.localPosition;
                return RilsRawValue.FromInlineF32(pos.x, pos.y, pos.z);
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectSetLocalPositionDesc, arguments =>
            {
                GameObject go = Resolve<GameObject>(handles, arguments[0]);
                RilsRawValue v = arguments[1];
                go.transform.localPosition = new Vector3(
                    v.GetInlineF32_0(),
                    v.GetInlineF32_1(),
                    v.GetInlineF32_2());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(GameObjectMoveLocalPositionDesc, arguments =>
            {
                Transform tr = Resolve<GameObject>(handles, arguments[0]).transform;
                Vector3 pos = tr.localPosition;
                pos.x += arguments[1].AsF32();
                pos.y += arguments[2].AsF32();
                pos.z += arguments[3].AsF32();
                tr.localPosition = pos;
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(TransformSetPositionXyzDesc, arguments =>
            {
                Transform tr = Resolve<Transform>(handles, arguments[0]);
                tr.position = new Vector3(
                    arguments[1].AsF32(),
                    arguments[2].AsF32(),
                    arguments[3].AsF32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(TransformMovePositionDesc, arguments =>
            {
                Transform tr = Resolve<Transform>(handles, arguments[0]);
                Vector3 pos = tr.position;
                pos.x += arguments[1].AsF32();
                pos.y += arguments[2].AsF32();
                pos.z += arguments[3].AsF32();
                tr.position = pos;
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(TransformSetLocalPositionXyzDesc, arguments =>
            {
                Transform tr = Resolve<Transform>(handles, arguments[0]);
                tr.localPosition = new Vector3(
                    arguments[1].AsF32(),
                    arguments[2].AsF32(),
                    arguments[3].AsF32());
                return RilsRawValue.Unit;
            }));

            registry.Register(RilsHostFunction.FromRaw(TransformMoveLocalPositionDesc, arguments =>
            {
                Transform tr = Resolve<Transform>(handles, arguments[0]);
                Vector3 pos = tr.localPosition;
                pos.x += arguments[1].AsF32();
                pos.y += arguments[2].AsF32();
                pos.z += arguments[3].AsF32();
                tr.localPosition = pos;
                return RilsRawValue.Unit;
            }));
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
                receiver: RilsHostReceiver.RefSelf,
                managedMemberName: canonicalName);

        private static T Resolve<T>(UnityObjectHandleTable handles, RilsRawValue value)
            where T : UnityEngine.Object
        {
            if (!handles.TryResolve(value.AsHostHandle(handles.SessionId), out T? target))
            {
                throw new InvalidOperationException(
                    $"Rils host handle does not reference a live {typeof(T).FullName}.");
            }
            return target!;
        }
    }
}
