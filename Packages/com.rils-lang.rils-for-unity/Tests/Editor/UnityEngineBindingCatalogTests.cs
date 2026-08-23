#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Rils.CSharp;

namespace RilsForUnity.Tests
{
    public sealed class UnityEngineBindingCatalogTests
    {
        [Test]
        public void CatalogDeclaresTheSupportedUnityObjectHierarchy()
        {
            IReadOnlyDictionary<string, RilsHostTypeDescriptor> types =
                UnityEngineBindingCatalog.Modules
                    .SelectMany(module => module.Descriptor.Types)
                    .GroupBy(type => type.Name, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            Assert.That(types["unity_engine::Object"].BaseTypeName, Is.Null);
            Assert.That(types["unity_engine::Component"].BaseTypeName, Is.EqualTo("unity_engine::Object"));
            Assert.That(types["unity_engine::Behaviour"].BaseTypeName, Is.EqualTo("unity_engine::Component"));
            Assert.That(types["unity_engine::MonoBehaviour"].BaseTypeName, Is.EqualTo("unity_engine::Behaviour"));
            Assert.That(types["unity_engine::GameObject"].BaseTypeName, Is.EqualTo("unity_engine::Object"));
            Assert.That(types["unity_engine::Transform"].BaseTypeName, Is.EqualTo("unity_engine::Component"));
            foreach (string name in new[]
            {
                "unity_engine::Object",
                "unity_engine::Component",
                "unity_engine::Behaviour",
                "unity_engine::MonoBehaviour",
                "unity_engine::GameObject",
                "unity_engine::Transform",
            })
            {
                Assert.That(types[name].TransportTag, Is.EqualTo(RilsValueTag.HostHandle), name);
                Assert.That(types[name].Kind, Is.EqualTo(RilsHostTypeKind.Opaque), name);
            }
            Assert.That(types["unity_engine::Vector2"].ValueLayout, Is.EqualTo(RilsHostValueLayout.F32x2));
            Assert.That(types["unity_engine::Vector3"].ValueLayout, Is.EqualTo(RilsHostValueLayout.F32x3));
            Assert.That(types["unity_engine::Quaternion"].ValueLayout, Is.EqualTo(RilsHostValueLayout.F32x4));
            Assert.That(types["unity_engine::Color"].ValueLayout, Is.EqualTo(RilsHostValueLayout.F32x4));
        }

        [Test]
        public void CatalogNamesAndStableIdsAreUnique()
        {
            UnityHostBindingModule[] modules = UnityEngineBindingCatalog.Modules.ToArray();
            RilsHostFunctionDescriptor[] functions = modules
                .SelectMany(module => module.Descriptor.Functions)
                .ToArray();

            Assert.That(modules.Select(module => module.Descriptor.Name), Is.Unique);
            Assert.That(functions.Select(function => function.Name), Is.Unique);
            Assert.That(functions.Select(function => function.FunctionId), Is.Unique);
            Assert.That(UnityEngineBindingCatalog.Capabilities, Is.Ordered.And.Unique);
        }

        [TestCase("unity_engine::game_object::active_in_hierarchy", RilsValueTag.Bool)]
        [TestCase("unity_engine::game_object::layer", RilsValueTag.I32)]
        [TestCase("unity_engine::component::transform", RilsValueTag.HostHandle)]
        [TestCase("unity_engine::behaviour::enabled", RilsValueTag.Bool)]
        [TestCase("unity_engine::transform::local_position_x", RilsValueTag.F32)]
        [TestCase("unity_engine::transform::local_position", RilsValueTag.InlineValue)]
        [TestCase("unity_engine::transform::set_local_scale", RilsValueTag.Unit)]
        [TestCase("unity_engine::Vector2::new", RilsValueTag.InlineValue)]
        [TestCase("unity_engine::Vector3::normalized", RilsValueTag.InlineValue)]
        [TestCase("unity_engine::Quaternion::euler", RilsValueTag.InlineValue)]
        [TestCase("unity_engine::Color::rgba", RilsValueTag.InlineValue)]
        [TestCase("unity_engine::time::unscaled_delta_time", RilsValueTag.F32)]
        [TestCase("unity_engine::time::in_fixed_time_step", RilsValueTag.Bool)]
        public void ExpandedSurfaceHasExpectedTransport(string name, RilsValueTag returnTag)
        {
            RilsHostFunctionDescriptor function = UnityEngineBindingCatalog.Modules
                .SelectMany(module => module.Descriptor.Functions)
                .Single(candidate => candidate.Name == name);

            Assert.That(function.ReturnParameter.Tag, Is.EqualTo(returnTag));
        }

        [Test]
        public void EveryCatalogModuleBuildsAHostManifestFragment()
        {
            foreach (UnityHostBindingModule module in UnityEngineBindingCatalog.Modules)
            {
                byte[] manifest = RilsHostManifestBuilder.Build(module.Descriptor);
                Assert.That(manifest, Is.Not.Empty, module.Descriptor.Name);
                Assert.That(BitConverter.ToUInt32(manifest, 8), Is.EqualTo(4U));
            }
        }

        [Test]
        public void UnityVector3UsesTheCanonicalInlineLayout()
        {
            RilsValue encoded = UnityEngineValueTransport.From(
                new UnityEngine.Vector3(1.25F, -2.5F, 3.75F));
            UnityEngine.Vector3 decoded = UnityEngineValueTransport.AsVector3(encoded);

            Assert.That(encoded.Tag, Is.EqualTo(RilsValueTag.InlineValue));
            Assert.That(decoded, Is.EqualTo(new UnityEngine.Vector3(1.25F, -2.5F, 3.75F)));
        }

        [Test]
        public void CatalogDispatchesInlineVectorValuesThroughTheNativeRuntime()
        {
            using var handles = new UnityObjectHandleTable();
            using var runtime = new RilsRuntime();
            using var hosts = new RilsHostRegistry(runtime);
            UnityEngineBindingCatalog.RegisterAll(hosts, handles);
            UnityEngineBindingCatalog.AllowAllCapabilities(hosts);
            hosts.Freeze();

            using RilsModule module = runtime.Compile(
                "use unity_engine::*; Vector3::new(1.25f32, 2.5f32, 3.75f32).z()",
                "unity-vector3-catalog-test.rils");
            using RilsInstance instance = module.CreateInstance();
            Assert.That(instance.Execute().AsF32(), Is.EqualTo(3.75F));

            runtime.Dispose();
        }
    }
}
