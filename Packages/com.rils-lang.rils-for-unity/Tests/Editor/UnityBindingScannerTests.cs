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
            Assert.That(BitConverter.ToUInt32(manifest, 8), Is.EqualTo(7));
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
            Assert.That(addComponent.mappedReturn, Is.EqualTo("T"));

            // Manifest v7 loose generic scan unlocks monomorphized Unity generics without System.Type companions.
            UnityBindingMemberReport instantiate = scan.Members
                .Select(member => member.Report)
                .Single(member =>
                    member.rilsMember == "unity_engine::Object::instantiate" &&
                    member.genericTypeParamName == "T" &&
                    member.mappedParameters == "T");
            Assert.That(instantiate.genericTypeParamBase, Is.EqualTo("unity_engine::Object"));
            Assert.That(instantiate.genericDispatchMode, Is.EqualTo("monomorphized"));
            Assert.That(instantiate.mappedReturn, Is.EqualTo("T"));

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
            Assert.That(gameObjectFind.mappedReturn, Is.EqualTo("unity_engine::GameObject"));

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
                        let mut host: GameObject = GameObject::find(""RilsGenericHostTest"");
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

                        let by_name: Component = host.get_component(""Transform"");
                        if by_name.name().len() > 0usize {
                            score = score + 640;
                        }

                        // Verify &string -> &str deref coercion and explicit .as_str() on overloaded host APIs,
                        // plus Unicode round-trip via borrowed &str setter and owned string getter.
                        let owned_type = ""Transform"".to_string();
                        let by_ref: Component = host.get_component(&owned_type);
                        let by_slice: Component = host.get_component(owned_type.as_str());
                        if by_ref.name().len() > 0usize && by_slice.name().len() > 0usize {
                            score = score + 1280;
                        }

                        host.set_name(""你好Unity"");
                        if host.name().as_str() == ""你好Unity"" {
                            score = score + 2560;
                        }

                        score
                    }
                ", "generated-generic-components.rils");

                using RilsInstance instance = module.CreateInstance();
                RilsValue result = instance.Call("test_components");
                Assert.That(result.AsI32(), Is.EqualTo(5110));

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
                        let go: GameObject = GameObject::find(""RilsDynamicGenericSource"");
                        let clone: GameObject = Object::instantiate::<GameObject>(go);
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
                Assert.That(instance.Call("run_dynamic_generics").AsI32(), Is.EqualTo(310));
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
                        let clone: GameObject = Object::instantiate::<GameObject>(host);
                        let _ = resources::load::<TextAsset>(""cfg"");
                        let mut dist: f32 = 0.0f32;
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
