#nullable enable
using Rils.CSharp;
using UnityEngine;

namespace RilsForUnity
{
    internal static class UnityEngineTimeBindings
    {
        internal static UnityHostBindingModule CreateModule()
        {
            const string capability = "unity_engine.time";
            return new UnityHostBindingModule(
                "unity_engine::time",
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_deltaTime():System.Single",
                    "delta_time",
                    () => RilsValue.From(Time.deltaTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_fixedDeltaTime():System.Single",
                    "fixed_delta_time",
                    () => RilsValue.From(Time.fixedDeltaTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_unscaledDeltaTime():System.Single",
                    "unscaled_delta_time",
                    () => RilsValue.From(Time.unscaledDeltaTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_fixedUnscaledDeltaTime():System.Single",
                    "fixed_unscaled_delta_time",
                    () => RilsValue.From(Time.fixedUnscaledDeltaTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_smoothDeltaTime():System.Single",
                    "smooth_delta_time",
                    () => RilsValue.From(Time.smoothDeltaTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_time():System.Single",
                    "time",
                    () => RilsValue.From(Time.time)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_fixedTime():System.Single",
                    "fixed_time",
                    () => RilsValue.From(Time.fixedTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_unscaledTime():System.Single",
                    "unscaled_time",
                    () => RilsValue.From(Time.unscaledTime)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_realtimeSinceStartup():System.Single",
                    "realtime_since_startup",
                    () => RilsValue.From(Time.realtimeSinceStartup)),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_timeScale():System.Single",
                    "time_scale",
                    () => RilsValue.From(Time.timeScale)),
                SetScalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.set_timeScale(System.Single):System.Void",
                    "set_time_scale",
                    value => Time.timeScale = value),
                Scalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_maximumDeltaTime():System.Single",
                    "maximum_delta_time",
                    () => RilsValue.From(Time.maximumDeltaTime)),
                SetScalar(
                    "UnityEngine.CoreModule:UnityEngine.Time.set_maximumDeltaTime(System.Single):System.Void",
                    "set_maximum_delta_time",
                    value => Time.maximumDeltaTime = value),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_frameCount():System.Int32",
                    "unity_engine::time::frame_count",
                    capability,
                    new RilsHostParameter(RilsValueTag.I32),
                    System.Array.Empty<RilsHostParameter>(),
                    (_, _) => RilsValue.From(Time.frameCount)),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_renderedFrameCount():System.Int32",
                    "unity_engine::time::rendered_frame_count",
                    capability,
                    new RilsHostParameter(RilsValueTag.I32),
                    System.Array.Empty<RilsHostParameter>(),
                    (_, _) => RilsValue.From(Time.renderedFrameCount)),
                new UnityHostFunctionBinding(
                    "UnityEngine.CoreModule:UnityEngine.Time.get_inFixedTimeStep():System.Boolean",
                    "unity_engine::time::in_fixed_time_step",
                    capability,
                    new RilsHostParameter(RilsValueTag.Bool),
                    System.Array.Empty<RilsHostParameter>(),
                    (_, _) => RilsValue.From(Time.inFixedTimeStep)));
        }

        private static UnityHostFunctionBinding Scalar(
            string canonicalManagedName,
            string name,
            System.Func<RilsValue> value)
        {
            return new UnityHostFunctionBinding(
                canonicalManagedName,
                $"unity_engine::time::{name}",
                "unity_engine.time",
                new RilsHostParameter(RilsValueTag.F32),
                System.Array.Empty<RilsHostParameter>(),
                (_, _) => value());
        }

        private static UnityHostFunctionBinding SetScalar(
            string canonicalManagedName,
            string name,
            System.Action<float> setter)
        {
            return new UnityHostFunctionBinding(
                canonicalManagedName,
                $"unity_engine::time::{name}",
                "unity_engine.time",
                new RilsHostParameter(RilsValueTag.Unit),
                new[] { new RilsHostParameter(RilsValueTag.F32) },
                (_, arguments) =>
                {
                    setter(arguments[0].AsF32());
                    return RilsValue.Unit;
                });
        }
    }
}
