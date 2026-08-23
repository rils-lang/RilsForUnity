#nullable enable
using Rils.CSharp;
using UnityEngine;

namespace RilsForUnity
{
    internal static class UnityEngineValueTransport
    {
        internal static RilsValue From(Vector2 value) =>
            RilsValue.From(RilsInlineValue.FromF32(value.x, value.y));

        internal static RilsValue From(Vector3 value) =>
            RilsValue.From(RilsInlineValue.FromF32(value.x, value.y, value.z));

        internal static RilsValue From(Quaternion value) =>
            RilsValue.From(RilsInlineValue.FromF32(value.x, value.y, value.z, value.w));

        internal static RilsValue From(Color value) =>
            RilsValue.From(RilsInlineValue.FromF32(value.r, value.g, value.b, value.a));

        internal static Vector2 AsVector2(RilsValue value)
        {
            RilsInlineValue payload = value.AsInlineValue();
            return new Vector2(payload.GetF32(0), payload.GetF32(1));
        }

        internal static Vector3 AsVector3(RilsValue value)
        {
            RilsInlineValue payload = value.AsInlineValue();
            return new Vector3(payload.GetF32(0), payload.GetF32(1), payload.GetF32(2));
        }
    }

    internal static class UnityEngineValueBindings
    {
        private static readonly RilsHostParameter Vector2Type =
            RilsHostParameter.NamedValue("unity_engine::Vector2");
        private static readonly RilsHostParameter Vector3Type =
            RilsHostParameter.NamedValue("unity_engine::Vector3");
        private static readonly RilsHostParameter QuaternionType =
            RilsHostParameter.NamedValue("unity_engine::Quaternion");
        private static readonly RilsHostParameter ColorType =
            RilsHostParameter.NamedValue("unity_engine::Color");
        private static readonly RilsHostParameter F32 = new RilsHostParameter(RilsValueTag.F32);

        internal static UnityHostBindingModule[] CreateModules() => new[]
        {
            CreateVector2Module(),
            CreateVector3Module(),
            CreateQuaternionModule(),
            CreateColorModule(),
        };

        private static UnityHostBindingModule CreateVector2Module()
        {
            return new UnityHostBindingModule(
                "unity_engine::Vector2",
                UnityEngineHostTypes.All,
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Vector2..ctor(System.Single,System.Single)",
                    "Vector2::new", Vector2Type, new[] { F32, F32 },
                    (_, values) => UnityEngineValueTransport.From(
                        new Vector2(values[0].AsF32(), values[1].AsF32()))),
                Vector2Scalar("x", value => value.x),
                Vector2Scalar("y", value => value.y),
                Vector2Scalar("magnitude", value => value.magnitude),
                Vector2Scalar("sqrMagnitude", value => value.sqrMagnitude, "sqr_magnitude"),
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Vector2.get_normalized():UnityEngine.Vector2",
                    "Vector2::normalized", Vector2Type, new[] { Vector2Type },
                    (_, values) => UnityEngineValueTransport.From(
                        UnityEngineValueTransport.AsVector2(values[0]).normalized),
                    RilsHostReceiver.RefSelf));
        }

        private static UnityHostBindingModule CreateVector3Module()
        {
            return new UnityHostBindingModule(
                "unity_engine::Vector3",
                UnityEngineHostTypes.All,
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Vector3..ctor(System.Single,System.Single,System.Single)",
                    "Vector3::new", Vector3Type, new[] { F32, F32, F32 },
                    (_, values) => UnityEngineValueTransport.From(new Vector3(
                        values[0].AsF32(), values[1].AsF32(), values[2].AsF32()))),
                Vector3Scalar("x", value => value.x),
                Vector3Scalar("y", value => value.y),
                Vector3Scalar("z", value => value.z),
                Vector3Scalar("magnitude", value => value.magnitude),
                Vector3Scalar("sqrMagnitude", value => value.sqrMagnitude, "sqr_magnitude"),
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Vector3.get_normalized():UnityEngine.Vector3",
                    "Vector3::normalized", Vector3Type, new[] { Vector3Type },
                    (_, values) => UnityEngineValueTransport.From(
                        UnityEngineValueTransport.AsVector3(values[0]).normalized),
                    RilsHostReceiver.RefSelf));
        }

        private static UnityHostBindingModule CreateQuaternionModule()
        {
            return new UnityHostBindingModule(
                "unity_engine::Quaternion",
                UnityEngineHostTypes.All,
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Quaternion.get_identity():UnityEngine.Quaternion",
                    "Quaternion::identity", QuaternionType,
                    System.Array.Empty<RilsHostParameter>(),
                    (_, _) => UnityEngineValueTransport.From(Quaternion.identity)),
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Quaternion.Euler(System.Single,System.Single,System.Single):UnityEngine.Quaternion",
                    "Quaternion::euler", QuaternionType, new[] { F32, F32, F32 },
                    (_, values) => UnityEngineValueTransport.From(Quaternion.Euler(
                        values[0].AsF32(), values[1].AsF32(), values[2].AsF32()))),
                InlineScalar("Quaternion", "Quaternion", "x", QuaternionType, 0),
                InlineScalar("Quaternion", "Quaternion", "y", QuaternionType, 1),
                InlineScalar("Quaternion", "Quaternion", "z", QuaternionType, 2),
                InlineScalar("Quaternion", "Quaternion", "w", QuaternionType, 3));
        }

        private static UnityHostBindingModule CreateColorModule()
        {
            return new UnityHostBindingModule(
                "unity_engine::Color",
                UnityEngineHostTypes.All,
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Color..ctor(System.Single,System.Single,System.Single)",
                    "Color::rgb", ColorType, new[] { F32, F32, F32 },
                    (_, values) => UnityEngineValueTransport.From(new Color(
                        values[0].AsF32(), values[1].AsF32(), values[2].AsF32()))),
                Binding(
                    "UnityEngine.CoreModule:UnityEngine.Color..ctor(System.Single,System.Single,System.Single,System.Single)",
                    "Color::rgba", ColorType, new[] { F32, F32, F32, F32 },
                    (_, values) => UnityEngineValueTransport.From(new Color(
                        values[0].AsF32(), values[1].AsF32(),
                        values[2].AsF32(), values[3].AsF32()))),
                InlineScalar("Color", "Color", "r", ColorType, 0),
                InlineScalar("Color", "Color", "g", ColorType, 1),
                InlineScalar("Color", "Color", "b", ColorType, 2),
                InlineScalar("Color", "Color", "a", ColorType, 3));
        }

        private static UnityHostFunctionBinding Vector2Scalar(
            string managedProperty,
            System.Func<Vector2, float> getter,
            string? rilsName = null) => Binding(
                $"UnityEngine.CoreModule:UnityEngine.Vector2.get_{managedProperty}():System.Single",
                $"Vector2::{rilsName ?? managedProperty}", F32, new[] { Vector2Type },
                (_, values) => RilsValue.From(getter(UnityEngineValueTransport.AsVector2(values[0]))),
                RilsHostReceiver.RefSelf);

        private static UnityHostFunctionBinding Vector3Scalar(
            string managedProperty,
            System.Func<Vector3, float> getter,
            string? rilsName = null) => Binding(
                $"UnityEngine.CoreModule:UnityEngine.Vector3.get_{managedProperty}():System.Single",
                $"Vector3::{rilsName ?? managedProperty}", F32, new[] { Vector3Type },
                (_, values) => RilsValue.From(getter(UnityEngineValueTransport.AsVector3(values[0]))),
                RilsHostReceiver.RefSelf);

        private static UnityHostFunctionBinding InlineScalar(
            string managedType,
            string rilsModule,
            string component,
            RilsHostParameter type,
            int index) => Binding(
                $"UnityEngine.CoreModule:UnityEngine.{managedType}.get_{component}():System.Single",
                $"{rilsModule}::{component}", F32, new[] { type },
                (_, values) => RilsValue.From(values[0].AsInlineValue().GetF32(index)),
                RilsHostReceiver.RefSelf);

        private static UnityHostFunctionBinding Binding(
            string canonicalManagedName,
            string relativeRilsName,
            RilsHostParameter returnParameter,
            RilsHostParameter[] parameters,
            System.Func<UnityObjectHandleTable, RilsValue[], RilsValue> handler,
            RilsHostReceiver receiver = RilsHostReceiver.None) =>
            new UnityHostFunctionBinding(
                canonicalManagedName,
                $"unity_engine::{relativeRilsName}",
                "unity_engine.math",
                returnParameter,
                parameters,
                handler,
                receiver);
    }
}
