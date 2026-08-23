#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;

namespace RilsForUnity
{
    internal static class UnityEngineHostTypes
    {
        private static readonly RilsHostTypeDescriptor[] TypeDescriptors =
        {
            new RilsHostTypeDescriptor("unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::Component", "unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::Behaviour", "unity_engine::Component"),
            new RilsHostTypeDescriptor("unity_engine::MonoBehaviour", "unity_engine::Behaviour"),
            new RilsHostTypeDescriptor("unity_engine::GameObject", "unity_engine::Object"),
            new RilsHostTypeDescriptor("unity_engine::Transform", "unity_engine::Component"),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Vector2", RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32, RilsHostValueFieldType.F32)),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Vector3", RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32, RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32)),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Quaternion", RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32, RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32, RilsHostValueFieldType.F32)),
            RilsHostTypeDescriptor.InlineValue(
                "unity_engine::Color", RilsHostValueLayout.FromFields(
                    RilsHostValueFieldType.F32, RilsHostValueFieldType.F32,
                    RilsHostValueFieldType.F32, RilsHostValueFieldType.F32)),
        };

        private static readonly IReadOnlyList<RilsHostTypeDescriptor> ReadOnlyTypeDescriptors =
            Array.AsReadOnly(TypeDescriptors);

        internal static IReadOnlyList<RilsHostTypeDescriptor> All => ReadOnlyTypeDescriptors;
    }
}
