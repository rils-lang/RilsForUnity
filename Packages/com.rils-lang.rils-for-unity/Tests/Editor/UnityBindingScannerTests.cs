using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Rils.Unity.Editor;
using Rils.CSharp;

namespace RilsForUnity.Tests
{
    public sealed class UnityBindingScannerTests
    {
        [Test]
        public void CoreModuleTypesAreClassifiedFromClrMetadata()
        {
            UnityBindingConfiguration configuration =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingReport report = UnityApiBindingScanner.Scan(configuration);

            CollectionAssert.Contains(report.assemblies, "UnityEngine.CoreModule");
            UnityBindingTypeReport vector3 = report.generatedTypes.Single(type =>
                type.managedType == "UnityEngine.Vector3");
            Assert.That(vector3.rilsType, Is.EqualTo("unity_engine::Vector3"));
            Assert.That(vector3.transport, Is.EqualTo("InlineValue"));
            Assert.That(vector3.layout, Is.EqualTo("fields(f32,f32,f32)"));
            Assert.That(vector3.byteLength, Is.EqualTo(12));

            UnityBindingTypeReport gameObject = report.generatedTypes.Single(type =>
                type.managedType == "UnityEngine.GameObject");
            Assert.That(gameObject.transport, Is.EqualTo("HostHandle"));

            UnityBindingTypeReport application = report.generatedTypes.Single(type =>
                type.managedType == "UnityEngine.Application");
            Assert.That(application.transport, Is.EqualTo("StaticModule"));
            Assert.That(report.generatedMembers.Any(member =>
                member.rilsMember == "unity_engine::application::is_playing"), Is.True);

            UnityBindingSkipReport matrix = report.skippedTypes.Single(type =>
                type.managedName == "UnityEngine.Matrix4x4");
            StringAssert.Contains("16-byte ABI payload", matrix.reason);
            Assert.That(report.generatedMembers.Count(member =>
                member.rilsMember == "unity_engine::Vector3::new"), Is.GreaterThanOrEqualTo(2));
            Assert.That(report.conflicts.Any(conflict =>
                conflict.rilsMember == "unity_engine::Vector3::new"), Is.False);
            Assert.That(report.generatedMembers.Any(member =>
                member.rilsMember == "unity_engine::Vector2::magnitude"), Is.True);
            Assert.That(report.conflicts.Any(conflict =>
                conflict.rilsMember == "unity_engine::Vector2::magnitude"), Is.False);
            Assert.That(report.conflicts, Is.Empty);
            Assert.That(report.skippedMembers.Any(member =>
                member.reason.Contains("type 'System.UInt16' has no supported host transport")),
                Is.False);
            Assert.That(report.generatedMembers.Any(member =>
                member.managedMember ==
                "Unity.Profiling.LowLevel.Unsafe.ProfilerUnsafeUtility.CategoryAi" &&
                member.mappedReturn == "u16"), Is.True);

            UnityBindingTypeReport cameraType = report.generatedTypes.Single(type =>
                type.managedType == "UnityEngine.CameraType");
            Assert.That(cameraType.transport, Is.EqualTo("Enum"));
            Assert.That(cameraType.enumUnderlying, Is.EqualTo("i32"));
            Assert.That(cameraType.enumVariants.Any(variant =>
                variant.rilsName == "Game"), Is.True);

            UnityBindingTypeReport hideFlags = report.generatedTypes.Single(type =>
                type.managedType == "UnityEngine.HideFlags");
            Assert.That(hideFlags.enumFlags, Is.True);

            UnityBindingTypeReport nestedEye = report.generatedTypes.Single(type =>
                type.managedType == "UnityEngine.Camera+MonoOrStereoscopicEye");
            Assert.That(nestedEye.rilsType,
                Is.EqualTo("unity_engine::camera::MonoOrStereoscopicEye"));
            Assert.That(report.generatedTypes.Any(type =>
                type.managedType.Contains("ADBannerView")), Is.False);
            Assert.That(report.skippedTypes.Any(type =>
                type.managedName.Contains("ADBannerView") &&
                type.reason.Contains("obsolete Unity API")), Is.True);
        }

        [Test]
        public void DetailedScanDrivesManifestAndStaticHandlerOutputs()
        {
            UnityBindingConfiguration configuration =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(configuration);

            Assert.That(configuration.ManifestDirectory, Is.EqualTo(".rils/manifest"));
            Assert.That(configuration.CSharpOutputDirectory,
                Is.EqualTo("Assets/RilsGenerated/Bindings"));
            Assert.That(scan.Members.Count(member =>
                member.Report.rilsMember == "unity_engine::Vector3::new"), Is.EqualTo(2));

            byte[] manifest = UnityBindingManifestEmitter.Emit(scan)["UnityEngine_CoreModule.rilshm"];
            Assert.That(Encoding.ASCII.GetString(manifest, 0, 8), Is.EqualTo("RILSHM\0\0"));
            Assert.That(BitConverter.ToUInt32(manifest, 8), Is.EqualTo(6));
            UnityBindingMemberReport getComponent = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::GameObject::get_component" &&
                    member.genericTypeParamName == "T");
            Assert.That(getComponent.genericTypeParamBase, Is.EqualTo("unity_engine::Component"));
            Assert.That(getComponent.mappedReturn, Is.EqualTo("Option<T>"));
            UnityBindingMemberReport addComponent = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::GameObject::add_component" &&
                    member.genericTypeParamName == "T");
            Assert.That(addComponent.genericTypeParamBase, Is.EqualTo("unity_engine::Component"));
            Assert.That(addComponent.mappedReturn, Is.EqualTo("T"));
            var sources = UnityBindingCSharpEmitter.Emit(scan);
            string catalog = sources["RilsGeneratedBindingCatalog.g.cs"];
            StringAssert.Contains(
                "((global::UnityEngine.CameraType)value.AsI32()).ToString()",
                catalog);
            StringAssert.Contains("ResolveHostType(ulong typeId)", catalog);
            StringAssert.Contains("BoxOptionalRaw(", catalog);
            string gameObjectBindings = sources["UnityEngine_GameObjectBindings.g.cs"];
            StringAssert.Contains("RilsGeneratedBindingSupport.ResolveHostType(arguments[1].AsU64())", gameObjectBindings);
            StringAssert.Contains("RilsGeneratedBindingSupport.BoxOptionalRaw(handles,", gameObjectBindings);
            string vector3 = sources["UnityEngine_Vector3Bindings.g.cs"];
            StringAssert.Contains("new global::UnityEngine.Vector3(arguments[0].AsF32(), arguments[1].AsF32())", vector3);
            StringAssert.Contains("new global::UnityEngine.Vector3(arguments[0].AsF32(), arguments[1].AsF32(), arguments[2].AsF32())", vector3);
            string application = sources["UnityEngine_ApplicationBindings.g.cs"];
            StringAssert.Contains("global::UnityEngine.Application.@isPlaying", application);
        }

        [Test]
        public void GeneratedOutputsAreCurrent()
        {
            Assert.DoesNotThrow(() => UnityBindingGenerator.Generate(check: true));
        }

        [Test]
        public void LifecycleSourceCompilesAgainstGeneratedManifest()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
            string sourcePath = Path.Combine(
                projectRoot, "Assets", "RilsTests", "Lifecycle", "Lifecycle.rils");
            string manifestRoot = Path.Combine(projectRoot, ".rils", "manifest");

            var runtime = new RilsRuntime();
            var hosts = new RilsHostRegistry(runtime);
            try
            {
                foreach (string manifestPath in Directory.GetFiles(
                             manifestRoot,
                             "*.rilshm",
                             SearchOption.AllDirectories))
                {
                    runtime.RegisterHostManifest(File.ReadAllBytes(manifestPath));
                }
                runtime.AllowStandardLibrary();
                hosts.AllowCapability("unity.generated.unityengine_coremodule");
                RoslynBindingManifestSynchronizer.InstallDiscoveredProviders();
                UnityGeneratedBindingRegistry.AllowInstalledCapabilities(hosts);
                hosts.Freeze();
                Assert.DoesNotThrow(() =>
                {
                    using RilsModule module = runtime.CompileFile(sourcePath);
                });
            }
            finally
            {
                runtime.Dispose();
                hosts.Dispose();
            }
        }

        [Test]
        public void GeneratedCatalogFormatsInlineValuesThroughTheirManagedType()
        {
            using var handles = new UnityObjectHandleTable();
            RilsValue value = RilsValue.From(RilsInlineValue.FromF32(1.25F, -2.5F, 3.75F));

            string? formatted = InvokeGeneratedCatalog(
                "TryFormat",
                "unity_engine::Vector3",
                value,
                new RilsHostFormatSpec(RilsFormatKind.Display),
                handles) as string;

            Assert.That(
                formatted,
                Is.EqualTo(new UnityEngine.Vector3(1.25F, -2.5F, 3.75F).ToString()));
        }

        [Test]
        public void GeneratedHandlersExecuteOverloadedConstructorFromRilsSource()
        {
            using var handles = new UnityObjectHandleTable();
            var runtime = new RilsRuntime();
            var hosts = new RilsHostRegistry(runtime);
            try
            {
                InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                hosts.Freeze();

                using RilsModule module = runtime.Compile(@"
                    use unity_engine::*;
                    let value: unity_engine::Vector3 = Vector3::new(3.0f32, 4.0f32);
                    value.x()
                ", "generated-vector3-overload.rils");
                using RilsInstance instance = module.CreateInstance();
                Assert.That(instance.Execute().AsF32(), Is.EqualTo(3.0F));
            }
            finally
            {
                runtime.Dispose();
                hosts.Dispose();
            }
        }

        [Test]
        public void GeneratedHandlersExecuteStaticApiContainerFromRilsSource()
        {
            using var handles = new UnityObjectHandleTable();
            var runtime = new RilsRuntime();
            var hosts = new RilsHostRegistry(runtime);
            try
            {
                InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                hosts.Freeze();

                using RilsModule module = runtime.Compile(
                    "unity_engine::application::is_playing()",
                    "generated-static-application.rils");
                using RilsInstance instance = module.CreateInstance();
                Assert.That(instance.Execute().AsBool(), Is.EqualTo(UnityEngine.Application.isPlaying));
            }
            finally
            {
                runtime.Dispose();
                hosts.Dispose();
            }
        }

        [Test]
        public void GeneratedHandlersExecuteGenericGetComponentAndAddComponentFromRilsSource()
        {
            using var handles = new UnityObjectHandleTable();
            var runtime = new RilsRuntime();
            var hosts = new RilsHostRegistry(runtime);
            var go = new UnityEngine.GameObject("RilsGenericHostTest");
            try
            {
                go.transform.position = new UnityEngine.Vector3(1.5F, 2.5F, 3.5F);
                runtime.AllowStandardLibrary();
                InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                hosts.Freeze();

                using RilsModule module = runtime.Compile(@"
                    use unity_engine::*;

                    pub fn test_components() -> i32 {
                        let host: GameObject = GameObject::find(""RilsGenericHostTest"".to_string());
                        let mut score: i32 = 0;

                        match host.get_component::<Transform>() {
                            Some(tf) => {
                                if tf.position().x() > 1.0f32 {
                                    score = score + 10;
                                }
                            },
                            None => {},
                        }

                        match host.get_component::<Camera>() {
                            Some(_) => { score = score + 1000; },
                            None => { score = score + 20; },
                        }

                        let mut added: Light = host.add_component::<Light>();
                        added.set_intensity(2.5f32);

                        match host.get_component::<Light>() {
                            Some(light) => {
                                if light.intensity() > 2.0f32 {
                                    score = score + 40;
                                }
                            },
                            None => {},
                        }

                        match host.get_component_in_children::<Light>() {
                            Some(_) => { score = score + 80; },
                            None => {},
                        }

                        match added.get_component::<Transform>() {
                            Some(_) => { score = score + 160; },
                            None => {},
                        }

                        match Object::find_object_of_type::<Transform>() {
                            Some(_) => { score = score + 320; },
                            None => {},
                        }

                        score
                    }
                ", "generated-generic-components.rils");

                using RilsInstance instance = module.CreateInstance();
                RilsValue result = instance.Call("test_components");
                Assert.That(result.AsI32(), Is.EqualTo(630));

                Assert.Throws<RilsException>(() =>
                {
                    using RilsModule invalid = runtime.Compile(@"
                        use unity_engine::*;
                        pub fn invalid_component(host: GameObject) -> i32 {
                            match host.get_component::<GameObject>() {
                                Some(_) => 1,
                                None => 0,
                            }
                        }
                    ", "generated-generic-invalid-bound.rils");
                });
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                runtime.Dispose();
                hosts.Dispose();
            }
        }

        [Test]
        public void AssemblyCatalogDiscoversRuntimeModulesAndExcludesEditorAssemblies()
        {
            var available = UnityBindingAssemblyCatalog.GetAvailableAssemblies(forceRefresh: true);
            Assert.That(available.Any(entry => entry.Name == "UnityEngine.CoreModule"), Is.True);
            Assert.That(available.All(entry => !entry.Name.StartsWith("UnityEditor.", StringComparison.Ordinal)), Is.True);
            Assert.That(available.All(entry => entry.Name != "Assembly-CSharp"), Is.True);
            Assert.That(available.All(entry => entry.Name != "RilsGeneratedBindings"), Is.True);

            UnityBindingAssemblyEntry? uiEntry = available.FirstOrDefault(entry => entry.Name == "UnityEngine.UI");
            if (uiEntry != null)
            {
                Assert.That(uiEntry.IsAsmdef, Is.True);
                UnityBindingConfiguration config = UnityBindingConfiguration.Create(
                    new[] { "UnityEngine.CoreModule", "UnityEngine.UI" });
                UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(config);
                var sources = UnityBindingCSharpEmitter.Emit(scan);
                StringAssert.Contains("\"UnityEngine.UI\"", sources["RilsGeneratedBindings.asmdef"]);
            }
        }

        private static object? InvokeGeneratedCatalog(string methodName, params object[] arguments)
        {
            Type? catalogType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType(
                    "RilsForUnity.Generated.RilsGeneratedBindingCatalog",
                    throwOnError: false))
                .SingleOrDefault(candidate => candidate != null);
            Assert.That(
                catalogType,
                Is.Not.Null,
                "Run Rils > Generate Unity Bindings before executing generated-binding tests.");
            MethodInfo? method = catalogType!.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Static);
            Assert.That(method, Is.Not.Null, $"Generated catalog method '{methodName}' is missing.");
            return method!.Invoke(null, arguments);
        }
    }
}
