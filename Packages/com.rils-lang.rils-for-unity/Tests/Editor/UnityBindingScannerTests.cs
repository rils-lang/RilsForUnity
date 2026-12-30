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
            Assert.That(BitConverter.ToUInt32(manifest, 8), Is.EqualTo(9));
            UnityBindingMemberReport getComponent = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::GameObject::get_component" &&
                    member.genericTypeParamName == "T");
            Assert.That(getComponent.genericTypeParamBase, Is.EqualTo("unity_engine::Component"));
            Assert.That(getComponent.genericDispatchMode, Is.EqualTo("type_erased"));
            Assert.That(getComponent.mappedReturn, Is.EqualTo("Option<T>"));
            UnityBindingMemberReport addComponent = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::GameObject::add_component" &&
                    member.genericTypeParamName == "T");
            Assert.That(addComponent.genericTypeParamBase, Is.EqualTo("unity_engine::Component"));
            Assert.That(addComponent.mappedReturn, Is.EqualTo("Option<T>"));

            // Manifest v7 loose generic scan unlocks monomorphized Unity generics without System.Type companions.
            UnityBindingMemberReport instantiate = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::Object::instantiate" &&
                    member.genericTypeParamName == "T" &&
                    member.mappedParameters == "T");
            Assert.That(instantiate.genericTypeParamBase, Is.EqualTo("unity_engine::Object"));
            Assert.That(instantiate.genericDispatchMode, Is.EqualTo("monomorphized"));
            Assert.That(instantiate.mappedReturn, Is.EqualTo("Option<T>"));

            UnityBindingMemberReport resourcesLoad = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::resources::load" &&
                    member.genericTypeParamName == "T" &&
                    member.mappedParameters == "&str");
            Assert.That(resourcesLoad.genericTypeParamBase, Is.EqualTo("unity_engine::Object"));
            Assert.That(resourcesLoad.genericDispatchMode, Is.EqualTo("monomorphized"));
            Assert.That(resourcesLoad.mappedReturn, Is.EqualTo("Option<T>"));

            UnityBindingMemberReport gameObjectFind = scan.Members
                .Select(member => member.Report)
                .Single(member => member.rilsMember == "unity_engine::GameObject::find");
            Assert.That(gameObjectFind.mappedParameters, Is.EqualTo("&str"));
            Assert.That(gameObjectFind.mappedReturn, Is.EqualTo("Option<unity_engine::GameObject>"));

            UnityBindingMemberReport gameObjectGetComponentByName = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::GameObject::get_component" &&
                    string.IsNullOrEmpty(member.genericTypeParamName) &&
                    member.mappedParameters == "unity_engine::GameObject,&str");
            Assert.That(gameObjectGetComponentByName.mappedReturn, Is.EqualTo("Option<unity_engine::Component>"));

            UnityBindingMemberReport transformParent = scan.Members
                .Select(member => member.Report)
                .Single(member => member.rilsMember == "unity_engine::Transform::parent");
            Assert.That(transformParent.mappedReturn, Is.EqualTo("Option<unity_engine::Transform>"));

            // Guaranteed non-null invariants stay non-Option<T>.
            Assert.That(scan.Members.Select(m => m.Report)
                .Single(m => m.rilsMember == "unity_engine::GameObject::transform").mappedReturn,
                Is.EqualTo("unity_engine::Transform"));
            Assert.That(scan.Members.Select(m => m.Report)
                .Single(m => m.rilsMember == "unity_engine::GameObject::game_object").mappedReturn,
                Is.EqualTo("unity_engine::GameObject"));
            Assert.That(scan.Members.Select(m => m.Report)
                .Single(m => m.rilsMember == "unity_engine::Component::transform").mappedReturn,
                Is.EqualTo("unity_engine::Transform"));
            Assert.That(scan.Members.Select(m => m.Report)
                .Single(m => m.rilsMember == "unity_engine::Component::game_object").mappedReturn,
                Is.EqualTo("unity_engine::GameObject"));
            Assert.That(scan.Members.Select(m => m.Report)
                .Single(m => m.rilsMember == "unity_engine::Transform::root").mappedReturn,
                Is.EqualTo("unity_engine::Transform"));
            Assert.That(scan.Members.Select(m => m.Report)
                .Single(m => m.rilsMember == "unity_engine::GameObject::new" && m.mappedParameters == "&str").mappedReturn,
                Is.EqualTo("unity_engine::GameObject"));

            UnityBindingMemberReport objectTryCast = scan.Members
                .Select(member => member.Report)
                .Single(member => member.rilsMember == "unity_engine::Object::try_cast");
            Assert.That(objectTryCast.genericTypeParamName, Is.EqualTo("T"));
            Assert.That(objectTryCast.genericTypeParamBase, Is.EqualTo("unity_engine::Object"));
            Assert.That(objectTryCast.genericDispatchMode, Is.EqualTo("type_erased"));
            Assert.That(objectTryCast.mappedReturn, Is.EqualTo("Option<T>"));

            UnityBindingMemberReport objectIsType = scan.Members
                .Select(member => member.Report)
                .Single(member => member.rilsMember == "unity_engine::Object::is_type");
            Assert.That(objectIsType.genericTypeParamName, Is.EqualTo("T"));
            Assert.That(objectIsType.genericTypeParamBase, Is.EqualTo("unity_engine::Object"));
            Assert.That(objectIsType.genericDispatchMode, Is.EqualTo("type_erased"));
            Assert.That(objectIsType.mappedReturn, Is.EqualTo("bool"));

            UnityBindingMemberReport objectIsValid = scan.Members
                .Select(member => member.Report)
                .Single(member => member.rilsMember == "unity_engine::Object::is_valid");
            Assert.That(objectIsValid.mappedParameters, Is.EqualTo("unity_engine::Object"));
            Assert.That(objectIsValid.mappedReturn, Is.EqualTo("bool"));

            UnityBindingMemberReport findFirst = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::Object::find_first_object_by_type" &&
                    member.genericTypeParamName == "T" &&
                    member.mappedParameters == "unity_engine::FindObjectsInactive");
            Assert.That(findFirst.genericTypeParamBase, Is.EqualTo("unity_engine::Object"));
            Assert.That(findFirst.genericDispatchMode, Is.EqualTo("monomorphized"));
            Assert.That(findFirst.mappedReturn, Is.EqualTo("Option<T>"));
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
            StringAssert.Contains("new RilsHostParameter(RilsValueTag.StrRef)", gameObjectBindings);
            StringAssert.Contains("arguments[0].AsStrRef()", gameObjectBindings);
            string objectBindings = sources["UnityEngine_ObjectBindings.g.cs"];
            StringAssert.Contains("targetType.IsInstanceOfType(receiver) ? arguments[0] : RilsRawValue.NullHandle", objectBindings);
            StringAssert.Contains("RilsRawValue.From(targetType.IsInstanceOfType(receiver))", objectBindings);
            StringAssert.Contains("RilsRawValue.From((receiver.@name) ?? string.Empty)", objectBindings);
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
                        let mut host: GameObject = GameObject::find(""RilsGenericHostTest"").unwrap();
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

                        let mut added: Light = host.add_component::<Light>().unwrap();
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

                        let by_name: Component = host.get_component(""Transform"").unwrap();
                        if by_name.name().len() > 0usize {
                            score = score + 640;
                        }

                        // Verify &string -> &str deref coercion and explicit .as_str() on overloaded host APIs,
                        // plus Unicode round-trip via borrowed &str setter and owned string getter.
                        let owned_type = ""Transform"".to_string();
                        let by_ref: Component = host.get_component(&owned_type).unwrap();
                        let by_slice: Component = host.get_component(owned_type.as_str()).unwrap();
                        if by_ref.name().len() > 0usize && by_slice.name().len() > 0usize {
                            score = score + 1280;
                        }

                        host.set_name(""你好Unity"");
                        if host.name().as_str() == ""你好Unity"" {
                            score = score + 2560;
                        }

                        // Verify Object::try_cast::<T>() and Object::is_type::<T>() inherited on Component.
                        if by_name.is_type::<Transform>() && by_name.is_type::<Component>() && !by_name.is_type::<Camera>() {
                            score = score + 5120;
                        }
                        match by_name.try_cast::<Transform>() {
                            Some(tf) => {
                                if tf.position().x() > 1.0f32 {
                                    score = score + 10240;
                                }
                            },
                            None => {},
                        }
                        match by_name.try_cast::<Camera>() {
                            Some(_) => { score = score + 100000; },
                            None => { score = score + 20480; },
                        }

                        // Verify non-generic nullable Unity APIs safely return None instead of throwing.
                        match GameObject::find(""__rils_nonexistent_go__"") {
                            Some(_) => { score = score + 100000; },
                            None => { score = score + 40960; },
                        }
                        match host.get_component(""NonExistentComponent"") {
                            Some(_) => { score = score + 100000; },
                            None => { score = score + 81920; },
                        }
                        // Guaranteed non-null transform()/root() return T directly; parent() returns Option<Transform>.
                        let host_tf: Transform = host.transform();
                        match host_tf.parent() {
                            Some(_) => { score = score + 100000; },
                            None => {
                                if host_tf.root().name().len() > 0usize {
                                    score = score + 163840;
                                }
                            },
                        }

                        // Verify if-let chain combining &str find, Option<Component>, try_cast::<Transform>(), and bool guard.
                        if let Some(found) = GameObject::find(""你好Unity"")
                            && let Some(comp) = found.get_component(""Transform"")
                            && let Some(tf) = comp.try_cast::<Transform>()
                            && tf.position().x() > 1.0f32
                        {
                            score = score + 327680;
                        }

                        score
                    }
                ", "generated-generic-components.rils");

                using RilsInstance instance = module.CreateInstance();
                RilsValue result = instance.Call("test_components");
                Assert.That(result.AsI32(), Is.EqualTo(655350));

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

                Assert.Throws<RilsException>(() =>
                {
                    using RilsModule invalidCast = runtime.Compile(@"
                        use unity_engine::*;
                        pub fn invalid_cast(host: GameObject) -> i32 {
                            match host.try_cast::<Vector3>() {
                                Some(_) => 1,
                                None => 0,
                            }
                        }
                    ", "generated-generic-invalid-cast-bound.rils");
                });

                Assert.Throws<RilsException>(() =>
                {
                    using RilsModule invalidMut = runtime.Compile(@"
                        use unity_engine::*;
                        pub fn invalid_mut_receiver(host: GameObject) {
                            let trans: Transform = host.transform();
                            trans.set_local_position(Vector3::new(1.0f32, 2.0f32, 3.0f32));
                        }
                    ", "generated-host-immutable-receiver.rils");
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
        public void EditorDynamicBinderExecutesMonomorphizedGenericsAndTreeShakenApisWithoutRecompile()
        {
            UnityBindingConfiguration configuration =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(configuration);
            byte[] manifest = UnityBindingManifestEmitter.Emit(scan)["UnityEngine_CoreModule.rilshm"];

            byte[] bytecode;
            RilsHostUsageReport usage;
            var compileRt = new RilsRuntime();
            var compileHosts = new RilsHostRegistry(compileRt);
            try
            {
                compileRt.AllowStandardLibrary();
                compileRt.RegisterHostManifest(manifest);
                compileRt.AllowCapability("unity.generated.unityengine_coremodule");
                compileRt.FreezeHostRegistry();
                compileRt.SetPassOptions(new RilsPassOptions(
                    genericPolicy: RilsGenericPolicy.PreferTypeErased,
                    enableInline: true,
                    deferHostLinkValidation: true));

                using RilsModule compiled = compileRt.Compile(@"
                    use unity_engine::*;

                    pub fn run_dynamic_generics() -> i32 {
                        let go: GameObject = GameObject::find(""RilsDynamicGenericSource"").unwrap();
                        let clone: GameObject = Object::instantiate::<GameObject>(go).unwrap();
                        let mut score: i32 = 0;

                        if clone.name().len() > 0usize {
                            score = score + 10;
                        }

                        match resources::load::<TextAsset>(""__rils_nonexistent_test_asset__"") {
                            Some(_) => { score = score + 1000; },
                            None => { score = score + 20; },
                        }

                        let owned_path = ""__rils_nonexistent_owned_test_asset__"".to_string();
                        match resources::load::<TextAsset>(&owned_path) {
                            Some(_) => { score = score + 2000; },
                            None => { score = score + 160; },
                        }

                        match Object::find_first_object_by_type::<Transform>(FindObjectsInactive::Include) {
                            Some(_) => { score = score + 40; },
                            None => {},
                        }

                        let a: Vector3 = Vector3::new(0.0f32, 0.0f32, 0.0f32);
                        let b: Vector3 = Vector3::new(3.0f32, 4.0f32, 0.0f32);
                        if Vector3::distance(a, b) > 4.9f32 {
                            score = score + 80;
                        }

                        let comp: Component = clone.get_component(""Transform"").unwrap();
                        if comp.is_type::<Transform>() && !comp.is_type::<Camera>() {
                            score = score + 320;
                        }
                        match comp.try_cast::<Transform>() {
                            Some(tf) => {
                                if tf.name().len() > 0usize {
                                    score = score + 640;
                                }
                            },
                            None => {},
                        }
                        match comp.try_cast::<Camera>() {
                            Some(_) => { score = score + 10000; },
                            None => { score = score + 1280; },
                        }

                        match GameObject::find(""__rils_missing_dynamic__"") {
                            Some(_) => { score = score + 100000; },
                            None => { score = score + 2560; },
                        }
                        match clone.get_component(""Camera"") {
                            Some(_) => { score = score + 100000; },
                            None => { score = score + 5120; },
                        }
                        match clone.transform().parent() {
                            Some(_) => { score = score + 100000; },
                            None => { score = score + 10240; },
                        }

                        Object::destroy_immediate(clone);
                        score
                    }
                ", "dynamic-generics-test.rils");
                usage = RilsHostUsageStore.ParseJson(compiled.ExportHostUsageJson());
                bytecode = compiled.GetBytecode();
            }
            finally
            {
                compileRt.Dispose();
                compileHosts.Dispose();
            }

            Assert.That(usage.generic_instantiations.Any(i =>
                i.canonical_name == "unity_engine::Object::instantiate" && i.monomorphized), Is.True);
            Assert.That(usage.generic_instantiations.Any(i =>
                i.canonical_name == "unity_engine::resources::load" && i.monomorphized), Is.True);
            Assert.That(usage.generic_instantiations.Any(i =>
                i.canonical_name == "unity_engine::Object::find_first_object_by_type" && i.monomorphized), Is.True);

            var go = new UnityEngine.GameObject("RilsDynamicGenericSource");
            using var handles = new UnityObjectHandleTable();
            var execRt = new RilsRuntime();
            var execHosts = new RilsHostRegistry(execRt);
            try
            {
                execRt.AllowStandardLibrary();
                execRt.RegisterHostManifest(manifest);
                // Intentionally DO NOT call static RegisterAll — bind EVERYTHING through Expression fallback!
                int bound = RilsEditorDynamicHostBinder.RegisterMissingBindings(
                    execHosts, handles, usage, scan);
                Assert.That(bound, Is.GreaterThanOrEqualTo(6));
                execHosts.Freeze();

                using RilsModule loaded = execRt.LoadBytecode(bytecode);
                loaded.ValidateHost();
                using RilsInstance instance = loaded.CreateInstance();
                Assert.That(instance.Call("run_dynamic_generics").AsI32(), Is.EqualTo(20470));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                execRt.Dispose();
                execHosts.Dispose();
            }
        }

        [Test]
        public void ForceMonomorphizedStaticSpecializationsAndDemandDrivenTreeShaking()
        {
            UnityBindingConfiguration configuration =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(configuration);
            byte[] manifest = UnityBindingManifestEmitter.Emit(scan)["UnityEngine_CoreModule.rilshm"];

            RilsHostUsageReport usage;
            var compileRt = new RilsRuntime();
            var compileHosts = new RilsHostRegistry(compileRt);
            try
            {
                compileRt.AllowStandardLibrary();
                compileRt.RegisterHostManifest(manifest);
                compileRt.AllowCapability("unity.generated.unityengine_coremodule");
                compileRt.FreezeHostRegistry();
                compileRt.SetPassOptions(new RilsPassOptions(
                    genericPolicy: RilsGenericPolicy.ForceMonomorphized,
                    enableInline: true,
                    deferHostLinkValidation: true));

                using RilsModule compiled = compileRt.Compile(@"
                    use unity_engine::*;

                    pub fn player_hot_path(host: GameObject) -> f32 {
                        let clone: GameObject = Object::instantiate::<GameObject>(host).unwrap();
                        let _ = resources::load::<TextAsset>(""cfg"");
                        let mut dist: f32 = 0.0f32;
                        if clone.is_type::<GameObject>() {
                            match clone.try_cast::<GameObject>() {
                                Some(_) => { dist = dist + 1.0f32; },
                                None => {},
                            }
                        }
                        match clone.get_component::<Transform>() {
                            Some(tf) => {
                                dist = Vector3::distance(tf.position(), Vector3::new(1.0f32, 2.0f32, 3.0f32));
                            },
                            None => {},
                        }
                        dist
                    }
                ", "player-monomorphized-test.rils");
                usage = RilsHostUsageStore.ParseJson(compiled.ExportHostUsageJson());
            }
            finally
            {
                compileRt.Dispose();
                compileHosts.Dispose();
            }

            Assert.That(usage.generic_instantiations.All(i => i.monomorphized), Is.True);
            Assert.That(usage.generic_instantiations.Any(i =>
                i.canonical_name == "unity_engine::GameObject::get_component"), Is.True);

            var fullSources = UnityBindingCSharpEmitter.Emit(scan, usage, treeShakeNonGeneric: false);
            var shakenSources = UnityBindingCSharpEmitter.Emit(scan, usage, treeShakeNonGeneric: true);

            Assert.That(shakenSources.ContainsKey("RilsGenericSpecializations.g.cs"), Is.True);
            string specs = shakenSources["RilsGenericSpecializations.g.cs"];
            StringAssert.Contains("receiver.@GetComponent<global::UnityEngine.Transform>()", specs);
            StringAssert.Contains("global::UnityEngine.Object.@Instantiate<global::UnityEngine.GameObject>(", specs);
            StringAssert.Contains("global::UnityEngine.Resources.@Load<global::UnityEngine.TextAsset>(arguments[0].AsStrRef())", specs);
            StringAssert.Contains("new RilsHostParameter(RilsValueTag.StrRef)", specs);
            StringAssert.Contains("return receiver is global::UnityEngine.GameObject ? arguments[0] : RilsRawValue.NullHandle;", specs);
            StringAssert.Contains("return RilsRawValue.From(receiver is global::UnityEngine.GameObject);", specs);
            StringAssert.Contains("RilsGenericSpecializationsBindings.Register(registry, handles);",
                shakenSources["RilsGeneratedBindingCatalog.g.cs"]);

            // Tree-shaking dramatically reduces emitted C# binding files and omits unused Unity classes.
            Assert.That(shakenSources.Count, Is.LessThan(fullSources.Count / 2));
            Assert.That(shakenSources.ContainsKey("UnityEngine_CameraBindings.g.cs"), Is.False);
            Assert.That(shakenSources.ContainsKey("UnityEngine_Vector3Bindings.g.cs"), Is.True);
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

            Assert.That(UnityApiBindingScanner.IsValidIdentifier("Initialize"), Is.True);
            Assert.That(UnityApiBindingScanner.IsValidIdentifier("_helper_1"), Is.True);
            Assert.That(
                UnityApiBindingScanner.IsValidIdentifier("Initialize$SlabAllocator_Try_000009B0$BurstDirectCall"),
                Is.False);
            Assert.That(UnityApiBindingScanner.IsValidIdentifier("<Foo>k__BackingField"), Is.False);
            Assert.That(UnityApiBindingScanner.IsValidIdentifier("List`1"), Is.False);
        }

        [Test]
        public void MathOperatorsAndOutParameterOptionsExecuteInUnity()
        {
            UnityBindingConfiguration configuration =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(configuration);
            Assert.That(scan.Report.conflicts, Is.Empty);

            Assert.That(scan.Report.generatedMembers.Any(m =>
                m.rilsMember == "unity_engine::Vector3::add" &&
                m.mappedParameters == "unity_engine::Vector3,unity_engine::Vector3" &&
                m.mappedReturn == "unity_engine::Vector3"), Is.True);
            Assert.That(scan.Report.generatedMembers.Any(m =>
                m.rilsMember == "unity_engine::Quaternion::mul" &&
                m.mappedParameters == "unity_engine::Quaternion,unity_engine::Vector3" &&
                m.mappedReturn == "unity_engine::Vector3"), Is.True);
            Assert.That(scan.Report.generatedMembers.Any(m =>
                m.rilsMember == "unity_engine::color_utility::try_parse_html_string" &&
                m.mappedParameters == "&str" &&
                m.mappedReturn == "Option<unity_engine::Color>"), Is.True);
            Assert.That(scan.Report.generatedMembers.Any(m =>
                m.rilsMember == "unity_engine::GameObject::try_get_component" &&
                m.genericDispatchMode == "type_erased" &&
                m.mappedReturn == "Option<T>"), Is.True);

            var go = new UnityEngine.GameObject("RilsOperatorAndOutTest");
            try
            {
                var runtime = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                var hosts = new RilsHostRegistry(runtime);
                try
                {
                    runtime.AllowStandardLibrary();
                    InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                    InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                    Rils.Unity.UnityNativeIntrinsicBinder.BindAll(hosts);
                    hosts.Freeze();

                    using RilsModule module = runtime.Compile(@"
                        use unity_engine::*;

                        pub fn run() -> f32 {
                            let go = GameObject::find(""RilsOperatorAndOutTest"").unwrap();
                            let mut pos = Vector3::new(1.0, 2.0, 3.0);
                            let dir = Vector3::new(0.0, 1.0, 0.0);
                            pos += dir * 2.5;
                            pos += 0.5 * dir;
                            pos -= Vector3::new(1.0, 0.0, 0.0);
                            let moved = pos;
                            let mut scaled_pos = moved;
                            scaled_pos *= 2.0;
                            scaled_pos /= 4.0;
                            let neg = -scaled_pos;
                            let rot_y = Quaternion::euler(0.0, 90.0, 0.0);
                            let rotated = rot_y * Vector3::forward();
                            let mut col = Color::new(0.25, 0.5, 0.0, 1.0);
                            col += Color::new(0.25, 0.0, 0.0, 0.0);

                            let mut score: f32 = 0.0;
                            if moved == Vector3::new(0.0, 5.0, 3.0) && moved != dir {
                                score += 1.0;
                            }
                            if rotated == Vector3::right() {
                                score += 1.0;
                            }
                            if (rot_y * rot_y) == Quaternion::euler(0.0, 180.0, 0.0) {
                                score += 1.0;
                            }
                            if col.r() == 0.5 && neg.y() == -2.5 {
                                score += 1.0;
                            }

                            if let Some(parsed) = color_utility::try_parse_html_string(""#FF0000"") {
                                if parsed.r() == 1.0 && parsed.g() == 0.0 {
                                    score += 10.0;
                                }
                            }
                            if let Some(_) = color_utility::try_parse_html_string(""not-a-color"") {
                                score += 1000.0;
                            }

                            if let Some(tf) = go.try_get_component::<Transform>() {
                                if tf == go.transform() {
                                    score += 100.0;
                                }
                            }
                            if let Some(_) = go.try_get_component::<Camera>() {
                                score += 2000.0;
                            }
                            score
                        }
                    ", "operator-and-out-test.rils");

                    using RilsInstance instance = module.CreateInstance();
                    RilsValue result = instance.Call("run");
                    Assert.That(result.AsF32(), Is.EqualTo(114.0f).Within(1e-4f));
                }
                finally
                {
                    runtime.Dispose();
                    hosts.Dispose();
                    handles.Dispose();
                }

                // Also verify Editor dynamic Expression binder executes operators & single-out Option<T>
                // without static generated handlers.
                byte[] manifest = UnityBindingManifestEmitter.Emit(scan)["UnityEngine_CoreModule.rilshm"];
                string dynamicSource = @"
                    use unity_engine::*;

                    pub fn run_dynamic() -> f32 {
                        let go = GameObject::find(""RilsOperatorAndOutTest"").unwrap();
                        let v = Vector3::new(1.0, 2.0, 3.0) + Vector3::new(3.0, 4.0, 5.0) * 2.0;
                        let mut score: f32 = v.x();
                        if let Some(c) = color_utility::try_parse_html_string(""#00FF00"") {
                            score = score + c.g() * 10.0;
                        }
                        if let Some(tf) = go.try_get_component::<Transform>() {
                            if tf == go.transform() {
                                score = score + 100.0;
                            }
                        }
                        score
                    }
                ";
                RilsHostUsageReport usage;
                var compileRt = new RilsRuntime();
                var compileHosts = new RilsHostRegistry(compileRt);
                try
                {
                    compileRt.AllowStandardLibrary();
                    compileRt.RegisterHostManifest(manifest);
                    compileRt.AllowCapability("unity.generated.unityengine_coremodule");
                    compileRt.FreezeHostRegistry();
                    compileRt.SetPassOptions(new RilsPassOptions(
                        genericPolicy: RilsGenericPolicy.PreferTypeErased,
                        enableInline: true,
                        deferHostLinkValidation: true));
                    using RilsModule compiled = compileRt.Compile(dynamicSource, "dynamic-op-out.rils");
                    usage = RilsHostUsageStore.ParseJson(compiled.ExportHostUsageJson());
                }
                finally
                {
                    compileRt.Dispose();
                    compileHosts.Dispose();
                }

                var dynRt = new RilsRuntime();
                var dynHandles = new UnityObjectHandleTable();
                var dynHosts = new RilsHostRegistry(dynRt);
                try
                {
                    dynRt.AllowStandardLibrary();
                    foreach (var pair in scan.Types
                        .Where(p => p.Value.transport != "StaticModule")
                        .OrderBy(p => UnityBindingManifestEmitter.InheritanceDepth(p.Key))
                        .ThenBy(p => p.Value.rilsType, StringComparer.Ordinal))
                    {
                        dynHosts.Register(UnityBindingManifestEmitter.TypeDescriptor(pair.Value));
                    }
                    int bound = RilsEditorDynamicHostBinder.RegisterMissingBindings(dynHosts, dynHandles, usage, scan);
                    Assert.That(bound, Is.GreaterThan(0));
                    dynHosts.Freeze();

                    using RilsModule dynModule = dynRt.Compile(dynamicSource, "dynamic-op-out.rils");
                    using RilsInstance dynInstance = dynModule.CreateInstance();
                    RilsValue dynResult = dynInstance.Call("run_dynamic");
                    // v.x() = 1 + 3*2 = 7, c.g()*10 = 10, tf == transform = 100 => 117
                    Assert.That(dynResult.AsF32(), Is.EqualTo(117.0f).Within(1e-4f));
                }
                finally
                {
                    dynRt.Dispose();
                    dynHosts.Dispose();
                    dynHandles.Dispose();
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void UnityApiPurityClassifierAndHostReadOptProduceIdenticalResultsWithFewerCalls()
        {
            UnityBindingConfiguration config =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(config);

            RilsHostFunctionPurity PurityOf(string rilsMember, bool isSetter = false)
            {
                UnityBindingMember member = scan.Members.First(m =>
                    string.Equals(m.Report.rilsMember, rilsMember, StringComparison.Ordinal) &&
                    (isSetter
                        ? (m.Accessor == UnityBindingAccessor.PropertySet || m.Accessor == UnityBindingAccessor.FieldSet)
                        : (m.Accessor != UnityBindingAccessor.PropertySet && m.Accessor != UnityBindingAccessor.FieldSet)));
                return UnityBindingManifestEmitter.ClassifyPurity(member);
            }

            Assert.That(PurityOf("unity_engine::time::delta_time"), Is.EqualTo(RilsHostFunctionPurity.FrameInvariant));
            Assert.That(PurityOf("unity_engine::GameObject::transform"), Is.EqualTo(RilsHostFunctionPurity.FrameInvariant));
            Assert.That(PurityOf("unity_engine::Transform::local_position"), Is.EqualTo(RilsHostFunctionPurity.ReadOnly));
            Assert.That(PurityOf("unity_engine::Transform::set_local_position", isSetter: true), Is.EqualTo(RilsHostFunctionPurity.Impure));
            Assert.That(PurityOf("unity_engine::GameObject::get_component"), Is.EqualTo(RilsHostFunctionPurity.ReadOnly));
            Assert.That(PurityOf("unity_engine::Vector3::new"), Is.EqualTo(RilsHostFunctionPurity.Pure));
            Assert.That(PurityOf("unity_engine::debug::draw_line"), Is.EqualTo(RilsHostFunctionPurity.Impure));

            byte[] manifest = UnityBindingManifestEmitter.Emit(scan)["UnityEngine_CoreModule.rilshm"];
            var go = new UnityEngine.GameObject("RilsHostReadOptTest");
            go.transform.localPosition = new UnityEngine.Vector3(3.0f, 4.0f, 5.0f);
            try
            {
                string source = @"
                    use unity_engine::*;

                    pub fn read_loop(n: i32) -> f32 {
                        let go = GameObject::find(""RilsHostReadOptTest"").unwrap();
                        let mut sum: f32 = 0.0;
                        let mut i: i32 = 0;
                        while i < n {
                            let dt = time::delta_time();
                            let tr = go.transform();
                            let pos = tr.local_position();
                            sum = sum + pos.x() + pos.y() + pos.z() + dt;
                            i = i + 1;
                        }
                        sum
                    }

                    pub fn write_barrier_loop(n: i32) -> f32 {
                        let go = GameObject::find(""RilsHostReadOptTest"").unwrap();
                        let mut sum: f32 = 0.0;
                        let mut i: i32 = 0;
                        while i < n {
                            let mut tr = go.transform();
                            let pos = tr.local_position();
                            sum = sum + pos.x();
                            tr.set_local_position(Vector3::new(pos.x() + 1.0, pos.y(), pos.z()));
                            i = i + 1;
                        }
                        sum
                    }
                ";

                float RunVariant(bool enableHostReadOpt, string fnName, int iterations)
                {
                    go.transform.localPosition = new UnityEngine.Vector3(3.0f, 4.0f, 5.0f);
                    var rt = new RilsRuntime();
                    var handles = new UnityObjectHandleTable();
                    var hosts = new RilsHostRegistry(rt);
                    try
                    {
                        rt.AllowStandardLibrary();
                        rt.RegisterHostManifest(manifest);
                        rt.AllowCapability("unity.generated.unityengine_coremodule");
                        rt.SetPassOptions(new RilsPassOptions(
                            genericPolicy: RilsGenericPolicy.PreferTypeErased,
                            enableInline: true,
                            deferHostLinkValidation: false,
                            enableHostReadOpt: enableHostReadOpt));

                        // Register minimal dynamic bindings from usage so execution uses the manifest's purity.
                        RilsHostUsageReport usage;
                        var probeRt = new RilsRuntime();
                        var probeHosts = new RilsHostRegistry(probeRt);
                        try
                        {
                            probeRt.AllowStandardLibrary();
                            probeRt.RegisterHostManifest(manifest);
                            probeRt.AllowCapability("unity.generated.unityengine_coremodule");
                            probeRt.FreezeHostRegistry();
                            probeRt.SetPassOptions(new RilsPassOptions(
                                genericPolicy: RilsGenericPolicy.PreferTypeErased,
                                enableInline: true,
                                deferHostLinkValidation: true,
                                enableHostReadOpt: enableHostReadOpt));
                            using RilsModule probeMod = probeRt.Compile(source, "host-read-opt.rils");
                            usage = RilsHostUsageStore.ParseJson(probeMod.ExportHostUsageJson());
                        }
                        finally
                        {
                            probeRt.Dispose();
                            probeHosts.Dispose();
                        }

                        RilsEditorDynamicHostBinder.RegisterMissingBindings(hosts, handles, usage, scan);
                        hosts.Freeze();

                        using RilsModule module = rt.Compile(source, "host-read-opt.rils");
                        using RilsInstance inst = module.CreateInstance();
                        RilsValue result = inst.Call(fnName, new[] { RilsValue.From(iterations) });
                        return result.AsF32();
                    }
                    finally
                    {
                        rt.Dispose();
                        hosts.Dispose();
                        handles.Dispose();
                    }
                }

                float optRead = RunVariant(true, "read_loop", 50);
                float unoptRead = RunVariant(false, "read_loop", 50);
                Assert.That(optRead, Is.EqualTo(unoptRead).Within(1e-3f));

                float optZero = RunVariant(true, "read_loop", 0);
                Assert.That(optZero, Is.EqualTo(0.0f).Within(1e-5f));

                // Write barrier: 3 + 4 + ... + 12 = 75.0 (must NOT cache stale local_position across set_local_position!)
                float optWrite = RunVariant(true, "write_barrier_loop", 10);
                float unoptWrite = RunVariant(false, "write_barrier_loop", 10);
                Assert.That(optWrite, Is.EqualTo(75.0f).Within(1e-3f));
                Assert.That(optWrite, Is.EqualTo(unoptWrite).Within(1e-3f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void UnityConstArgPreHashRewritesShaderAndMaterialPropertyToId()
        {
            UnityBindingConfiguration config =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(config);
            var coreMembers = scan.Members
                .Where(m => string.Equals(m.Report.assembly, "UnityEngine.CoreModule", StringComparison.Ordinal))
                .ToList();
            RilsHostConstArgRewrite[] rewrites =
                UnityBindingManifestEmitter.DiscoverConstArgRewrites(coreMembers);
            Assert.That(rewrites.Length, Is.GreaterThan(10),
                "Expected automatic discovery of Material/Shader string->int overloads.");

            string source = @"
                use unity_engine::*;

                const WEIGHT_PROP: &str = ""_RilsTestWeight"";

                pub fn run_shader_globals(n: i32) -> f32 {
                    let mut i: i32 = 0;
                    let mut sum: f32 = 0.0;
                    while i < n {
                        Shader::set_global_float(""_RilsTestAlpha"", 0.75);
                        Shader::set_global_float(WEIGHT_PROP, 1.25);
                        sum = sum + Shader::get_global_float(""_RilsTestAlpha"") + Shader::get_global_float(WEIGHT_PROP);
                        i = i + 1;
                    }
                    sum
                }

                pub fn run_direct_id(n: i32) -> i32 {
                    let mut i: i32 = 0;
                    let mut last: i32 = 0;
                    while i < n {
                        last = Shader::property_to_id(""_RilsTestAlpha"");
                        i = i + 1;
                    }
                    last
                }
            ";

            (float globalVal, int idVal) RunVariant(bool enableConstArgOpt)
            {
                var rt = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                var hosts = new RilsHostRegistry(rt);
                try
                {
                    rt.AllowStandardLibrary();
                    InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                    InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                    Rils.Unity.UnityNativeIntrinsicBinder.BindAll(hosts);
                    hosts.Freeze();
                    rt.SetPassOptions(new RilsPassOptions(
                        genericPolicy: RilsGenericPolicy.PreferTypeErased,
                        enableInline: true,
                        deferHostLinkValidation: false,
                        enableHostReadOpt: true,
                        enableHostConstArgOpt: enableConstArgOpt));

                    using RilsModule module = rt.Compile(source, "const-arg-prehash.rils");
                    using RilsInstance inst = module.CreateInstance();
                    float globalVal = inst.Call("run_shader_globals", new[] { RilsValue.From(20) }).AsF32();
                    int idVal = inst.Call("run_direct_id", new[] { RilsValue.From(20) }).AsI32();
                    return (globalVal, idVal);
                }
                finally
                {
                    rt.Dispose();
                    hosts.Dispose();
                    handles.Dispose();
                }
            }

            var opt = RunVariant(true);
            var unopt = RunVariant(false);
            Assert.That(opt.globalVal, Is.EqualTo(40.0f).Within(1e-3f));
            Assert.That(opt.globalVal, Is.EqualTo(unopt.globalVal).Within(1e-3f));
            Assert.That(opt.idVal, Is.EqualTo(UnityEngine.Shader.PropertyToID("_RilsTestAlpha")));
            Assert.That(opt.idVal, Is.EqualTo(unopt.idVal));
        }

        [Test]
        public void UnityCallFusionFusesTransformPairAndRmw()
        {
            UnityBindingConfiguration config =
                UnityBindingConfiguration.LoadProjectConfiguration();
            UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(config);
            var coreMembers = scan.Members
                .Where(m => string.Equals(m.Report.assembly, "UnityEngine.CoreModule", StringComparison.Ordinal))
                .ToList();
            RilsHostCallFusionRule[] fusions =
                UnityBindingManifestEmitter.DiscoverCallFusions(coreMembers);
            Assert.That(fusions.Length, Is.EqualTo(8),
                "Expected 2 Transform pair rules + 6 Transform Vector3 RMW rules.");

            string source = @"
                use unity_engine::*;

                pub fn run_fusion(n: i32) {
                    let mut tr = GameObject::find(""RilsCallFusionTest"").unwrap().transform();
                    let mut i: i32 = 0;
                    let mut f: f32 = 0.0;
                    while i < n {
                        tr.set_position(Vector3::new(f, f * 2.0, f * 3.0));
                        tr.set_rotation(Quaternion::euler(f, 0.0, 0.0));
                        tr.set_local_rotation(Quaternion::euler(0.0, f, 0.0));
                        tr.set_local_position(Vector3::new(f, 1.0, 2.0));
                        let p = tr.local_position();
                        tr.set_local_position(Vector3::add(p, Vector3::new(0.25, 0.5, 0.75)));
                        let next_sub = Vector3::sub(tr.local_position(), Vector3::new(0.1, 0.2, 0.3));
                        tr.set_local_position(next_sub);
                        let sc = tr.local_scale();
                        tr.set_local_scale(Vector3::add(sc, Vector3::new(0.01, 0.02, 0.03)));
                        f = f + 1.0;
                        i = i + 1;
                    }
                }
            ";

            (UnityEngine.Vector3 pos, UnityEngine.Quaternion rot, UnityEngine.Vector3 lpos, UnityEngine.Quaternion lrot, UnityEngine.Vector3 scale)
                RunVariant(bool enableFusion)
            {
                var go = new UnityEngine.GameObject("RilsCallFusionTest");
                var rt = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                var hosts = new RilsHostRegistry(rt);
                try
                {
                    go.transform.localScale = UnityEngine.Vector3.one;
                    rt.AllowStandardLibrary();
                    InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                    InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                    Rils.Unity.UnityNativeIntrinsicBinder.BindAll(hosts);
                    hosts.Freeze();
                    rt.SetPassOptions(new RilsPassOptions(
                        genericPolicy: RilsGenericPolicy.PreferTypeErased,
                        enableInline: true,
                        deferHostLinkValidation: false,
                        enableHostReadOpt: true,
                        enableHostConstArgOpt: true,
                        enableHostCallFusion: enableFusion));

                    using RilsModule module = rt.Compile(source, "call-fusion.rils");
                    using RilsInstance inst = module.CreateInstance();
                    inst.Call("run_fusion", new[] { RilsValue.From(12) });
                    return (
                        go.transform.position,
                        go.transform.rotation,
                        go.transform.localPosition,
                        go.transform.localRotation,
                        go.transform.localScale);
                }
                finally
                {
                    rt.Dispose();
                    hosts.Dispose();
                    handles.Dispose();
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }

            var opt = RunVariant(true);
            var unopt = RunVariant(false);
            Assert.That(UnityEngine.Vector3.Distance(opt.pos, unopt.pos), Is.LessThan(1e-4f));
            Assert.That(UnityEngine.Quaternion.Angle(opt.rot, unopt.rot), Is.LessThan(1e-3f));
            Assert.That(UnityEngine.Vector3.Distance(opt.lpos, unopt.lpos), Is.LessThan(1e-4f));
            Assert.That(UnityEngine.Quaternion.Angle(opt.lrot, unopt.lrot), Is.LessThan(1e-3f));
            Assert.That(UnityEngine.Vector3.Distance(opt.scale, unopt.scale), Is.LessThan(1e-4f));
        }

        [Test]
        public void ExtendedNativeIntrinsicsMatchUnityMathParity()
        {
            string source = @"
                use unity_engine::*;

                pub fn check_quat_parity() -> f32 {
                    let id = Quaternion::identity();
                    let q1 = Quaternion::euler(15.0, 45.0, -30.0);
                    let q2 = Quaternion::euler(Vector3::new(-20.0, 120.0, 60.0));
                    let q_aa = Quaternion::angle_axis(65.0, Vector3::new(0.0, 1.0, 1.0));
                    let q_inv = Quaternion::inverse(q1);
                    let q_norm = Quaternion::normalize(Quaternion::new(1.0, 2.0, 3.0, 4.0));
                    let q_lerp = Quaternion::lerp(q1, q2, 0.35);
                    let q_slerp = Quaternion::slerp(q1, q2, 0.35);
                    let q_rt = Quaternion::rotate_towards(q1, q2, 20.0);
                    let q_look1 = Quaternion::look_rotation(Vector3::new(1.0, 0.25, 2.0));
                    let q_look2 = Quaternion::look_rotation(Vector3::new(-1.0, 0.5, 1.0), Vector3::new(0.1, 1.0, 0.0));
                    let d = Quaternion::dot(q1, q2);
                    let ang = Quaternion::angle(q1, q2);
                    let v = Vector3::new(1.0, 2.0, 3.0);
                    let rv: Vector3 = Quaternion::mul(q_slerp, v);
                    let rlook: Vector3 = Quaternion::mul(q_look1, Vector3::forward());
                    id.w() + q_aa.x() + q_inv.y() + q_norm.z() + q_lerp.w() +
                    q_rt.x() + q_look2.y() + d + ang * 0.01 + rv.x() + rv.y() + rlook.z()
                }

                pub fn check_vec_and_color_parity() -> f32 {
                    let v3a = Vector3::new(1.0, 2.0, 3.0);
                    let v3b = Vector3::new(4.0, -1.0, 2.0);
                    let v3_mt = Vector3::move_towards(v3a, v3b, 1.5);
                    let v3_cm = Vector3::clamp_magnitude(v3a, 2.0);
                    let v3_pr = Vector3::project(v3a, v3b);
                    let v3_pp = Vector3::project_on_plane(v3a, Vector3::up());
                    let v3_rf = Vector3::reflect(v3a, Vector3::up());
                    let v3_ang = Vector3::angle(v3a, v3b);
                    let v3_sang = Vector3::signed_angle(v3a, v3b, Vector3::up());

                    let v2a = Vector2::new(3.0, 4.0);
                    let v2b = Vector2::new(-1.0, 2.0);
                    let v2_mt = Vector2::move_towards(v2a, v2b, 2.0);
                    let v2_cm = Vector2::clamp_magnitude(v2a, 2.5);
                    let v2_mn = Vector2::min(v2a, v2b);
                    let v2_mx = Vector2::max(v2a, v2b);
                    let v2_sc = Vector2::scale(v2a, v2b);
                    let v2_rf = Vector2::reflect(v2a, Vector2::up());
                    let v2_pe = Vector2::perpendicular(v2a);
                    let v2_ang = Vector2::angle(v2a, v2b);
                    let v2_sang = Vector2::signed_angle(v2a, v2b);

                    let v4a = Vector4::new(1.0, 2.0, 3.0, 4.0);
                    let v4b = Vector4::new(2.0, -1.0, 0.5, 1.5);
                    let v4_lerp = Vector4::lerp(v4a, v4b, 0.4);
                    let v4_mt = Vector4::move_towards(v4a, v4b, 1.0);
                    let v4_proj = Vector4::project(v4a, v4b);
                    let v4_norm = v4a.normalized();
                    let v4_z = Vector4::zero();
                    let v4_o = Vector4::one();

                    let c = Color::lerp(Color::red(), Color::yellow(), 0.5);
                    let c2 = Color::add(Color::cyan(), Color::gray());

                    v3_mt.x() + v3_cm.y() + v3_pr.z() + v3_pp.x() + v3_rf.y() + (v3_ang + v3_sang) * 0.01 +
                    v2_mt.x() + v2_cm.y() + v2_mn.x() + v2_mx.y() + v2_sc.x() + v2_rf.y() + v2_pe.x() + (v2_ang + v2_sang) * 0.01 +
                    Vector4::dot(v4a, v4b) + v4a.magnitude() + Vector4::distance(v4a, v4b) +
                    v4_lerp.w() + v4_mt.x() + v4_proj.y() + v4_norm.z() + v4_z.x() + v4_o.w() +
                    c.grayscale() + c.max_color_component() + c2.r()
                }
            ";

            (int boundCount, float quatVal, float vecColorVal) RunVariant(bool bindIntrinsics)
            {
                var rt = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                var hosts = new RilsHostRegistry(rt);
                try
                {
                    rt.AllowStandardLibrary();
                    InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                    InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                    int bound = bindIntrinsics ? Rils.Unity.UnityNativeIntrinsicBinder.BindAll(hosts) : 0;
                    hosts.Freeze();

                    using RilsModule module = rt.Compile(source, "extended-intrinsics.rils");
                    using RilsInstance inst = module.CreateInstance();
                    float qv = inst.Call("check_quat_parity", Array.Empty<RilsValue>()).AsF32();
                    float vv = inst.Call("check_vec_and_color_parity", Array.Empty<RilsValue>()).AsF32();
                    return (bound, qv, vv);
                }
                finally
                {
                    rt.Dispose();
                    hosts.Dispose();
                    handles.Dispose();
                }
            }

            var intrinsic = RunVariant(true);
            var managed = RunVariant(false);
            Assert.That(intrinsic.boundCount, Is.GreaterThanOrEqualTo(110),
                "Expected expanded zero-FFI native intrinsics to bind cleanly.");
            Assert.That(intrinsic.quatVal, Is.EqualTo(managed.quatVal).Within(1e-3f),
                "Quaternion native intrinsics must match UnityEngine.Quaternion.");
            Assert.That(intrinsic.vecColorVal, Is.EqualTo(managed.vecColorVal).Within(1e-3f),
                "Vector/Color native intrinsics must match UnityEngine math.");
        }

        [Test]
        public void ObjectIsValidAndSafeEqualityOnDestroyedHandles()
        {
            string source = @"
                use unity_engine::*;

                pub fn check_liveness_and_eq() -> i32 {
                    let a = GameObject::new(""LiveA"");
                    let b = GameObject::new(""LiveB"");
                    let c = GameObject::new(""LiveC"");
                    let tf_a = a.transform();

                    if !a.is_valid() || !b.is_valid() || !tf_a.is_valid() {
                        return -1;
                    }
                    if !(a == a) || (a == b) || !(a != b) {
                        return -2;
                    }

                    // Destroy a and c immediately mid-frame.
                    Object::destroy_immediate(a);
                    Object::destroy_immediate(c);

                    // is_valid must reflect destruction (not cached across destroy_immediate) and never throw.
                    if a.is_valid() || tf_a.is_valid() || c.is_valid() || !b.is_valid() {
                        return -3;
                    }

                    // Equality / inequality on destroyed handles must follow Unity C# null-object semantics and never throw.
                    if (a == b) || !(a != b) || !(a == c) || (a != c) {
                        return -4;
                    }

                    Object::destroy_immediate(b);
                    if b.is_valid() {
                        return -7;
                    }
                    42
                }
            ";

            // 1. Static generated bindings path
            {
                var rt = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                var hosts = new RilsHostRegistry(rt);
                try
                {
                    rt.AllowStandardLibrary();
                    InvokeGeneratedCatalog("RegisterAll", hosts, handles);
                    InvokeGeneratedCatalog("AllowAllCapabilities", hosts);
                    hosts.Freeze();

                    using RilsModule module = rt.Compile(source, "object-liveness-static.rils");
                    using RilsInstance inst = module.CreateInstance();
                    int result = inst.Call("check_liveness_and_eq", Array.Empty<RilsValue>()).AsI32();
                    Assert.That(result, Is.EqualTo(42), "Static generated bindings liveness/equality check failed.");
                    Assert.That(handles.Count, Is.EqualTo(0),
                        "Destroyed Unity object slots should be eagerly reclaimed on IsAlive/TryResolve.");
                }
                finally
                {
                    rt.Dispose();
                    hosts.Dispose();
                    handles.Dispose();
                }
            }

            // 2. Editor dynamic host binder path
            {
                UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(
                    UnityBindingConfiguration.LoadProjectConfiguration());
                byte[] manifest = UnityBindingManifestEmitter.Emit(scan)["UnityEngine_CoreModule.rilshm"];

                RilsHostUsageReport usage;
                var compileRt = new RilsRuntime();
                var compileHosts = new RilsHostRegistry(compileRt);
                try
                {
                    compileRt.AllowStandardLibrary();
                    compileRt.RegisterHostManifest(manifest);
                    compileRt.AllowCapability("unity.generated.unityengine_coremodule");
                    compileRt.FreezeHostRegistry();
                    compileRt.SetPassOptions(new RilsPassOptions(
                        genericPolicy: RilsGenericPolicy.PreferTypeErased,
                        enableInline: true,
                        deferHostLinkValidation: true));
                    using RilsModule compiled = compileRt.Compile(source, "object-liveness-dynamic-usage.rils");
                    usage = RilsHostUsageStore.ParseJson(compiled.ExportHostUsageJson());
                }
                finally
                {
                    compileRt.Dispose();
                    compileHosts.Dispose();
                }

                var rt = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                var hosts = new RilsHostRegistry(rt);
                try
                {
                    rt.AllowStandardLibrary();
                    rt.RegisterHostManifest(manifest);
                    int bound = RilsEditorDynamicHostBinder.RegisterMissingBindings(hosts, handles, usage, scan);
                    Assert.That(bound, Is.GreaterThan(0));
                    hosts.Freeze();

                    using RilsModule module = rt.Compile(source, "object-liveness-dynamic.rils");
                    using RilsInstance inst = module.CreateInstance();
                    int result = inst.Call("check_liveness_and_eq", Array.Empty<RilsValue>()).AsI32();
                    Assert.That(result, Is.EqualTo(42), "Dynamic host binder liveness/equality check failed.");
                    Assert.That(handles.Count, Is.EqualTo(0),
                        "Destroyed Unity object slots should be eagerly reclaimed via dynamic binder too.");
                }
                finally
                {
                    rt.Dispose();
                    hosts.Dispose();
                    handles.Dispose();
                }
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
