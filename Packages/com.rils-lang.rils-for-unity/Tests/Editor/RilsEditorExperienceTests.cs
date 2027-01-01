#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Rils.CSharp;
using Rils.Unity;
using Rils.Unity.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace RilsForUnity.Tests
{
    public sealed class RilsEditorExperienceTests
    {
        private sealed class MemoryBytecodeProvider : IRilsArtifactProvider
        {
            private readonly string _key;
            public byte[] Bytecode { get; set; }

            public MemoryBytecodeProvider(string key, byte[] bytecode)
            {
                _key = key;
                Bytecode = bytecode;
            }

            public byte[]? TryLoadBytecode(string artifactKey) =>
                string.Equals(artifactKey, _key, StringComparison.Ordinal) ? Bytecode : null;

            public byte[]? TryLoadHostManifest() => null;
        }

        [Test]
        public void SourceDiagnosticsConvertUtf8ByteOffsetsToLineColumnAndClickableLink()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "rils_diag_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, "diag_sample.rils");
            try
            {
                // Includes multibyte UTF-8 characters on line 1 and line 2 before the error token.
                string content = "// 注释 line1\nlet 值 = unknown_symbol;\n";
                byte[] utf8 = new UTF8Encoding(false).GetBytes(content);
                File.WriteAllBytes(filePath, utf8);

                int tokenCharIndex = content.IndexOf("unknown_symbol", StringComparison.Ordinal);
                int startByte = new UTF8Encoding(false).GetByteCount(content.Substring(0, tokenCharIndex));
                int endByte = startByte + "unknown_symbol".Length;

                RilsSourceDiagnostics.ComputeLineColFromUtf8ByteOffset(utf8, startByte, out int line, out int col);
                Assert.That(line, Is.EqualTo(2));
                // "let 值 = " has 8 UTF-16 chars, so 1-based column is 9.
                Assert.That(col, Is.EqualTo(9));

                bool ok = RilsSourceDiagnostics.TryResolveLocation(filePath, (ulong)startByte, (ulong)endByte, out RilsSourceLocation loc);
                Assert.That(ok, Is.True);
                Assert.That(loc.Line, Is.EqualTo(2));
                Assert.That(loc.Column, Is.EqualTo(9));
                StringAssert.Contains("unknown_symbol", loc.Snippet);
                StringAssert.Contains("^^^^^^^^^^^^^^", loc.Snippet);

                string link = RilsSourceDiagnostics.FormatConsoleLink(loc);
                StringAssert.Contains("<a href=\"", link);
                StringAssert.Contains("line=\"2\"", link);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Test]
        public void DragDropAttacherBindsEntryAssetToGameObject()
        {
            var script = ScriptableObject.CreateInstance<RilsScriptAsset>();
            script.Initialize("Assets/Fake/TestDrag.rils", "fake_drag.rilsbc", string.Empty, true);
            var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
            entry.Initialize(script, "DragAgent", RilsLifecycleFlags.Update);
            var go = new GameObject("DragTargetGo");
            try
            {
                var extracted = RilsDragDropAttacher.ExtractDraggedEntries(new UnityEngine.Object[] { entry });
                Assert.That(extracted.Count, Is.EqualTo(1));
                Assert.That(extracted[0], Is.SameAs(entry));

                RilsBehaviour attached = RilsDragDropAttacher.AttachEntry(go, entry);
                Assert.That(attached, Is.Not.Null);
                Assert.That(attached.Entry, Is.SameAs(entry));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(entry);
                UnityEngine.Object.DestroyImmediate(script);
            }
        }

        [Test]
        public void HotReloadInPlaceSwapsBytecodeAndPreservesLiveBehaviourFieldState()
        {
            const string v1Source = @"
                use unity_engine::*;

                #[unity(serializable)]
                pub struct CounterAgent {
                    pub ticks: i32,
                    pub tag: string,
                }

                impl Default for CounterAgent {
                    fn default() -> CounterAgent {
                        CounterAgent { ticks: 0, tag: ""v1"".to_string() }
                    }
                }

                impl RilsBehaviour for CounterAgent {
                    fn update(&mut self, _host: GameObject, _dt: f32) {
                        self.ticks += 1;
                    }
                }
            ";

            const string v2Source = @"
                use unity_engine::*;

                #[unity(serializable)]
                pub struct CounterAgent {
                    pub ticks: i32,
                    pub tag: string,
                }

                impl Default for CounterAgent {
                    fn default() -> CounterAgent {
                        CounterAgent { ticks: 0, tag: ""v2"".to_string() }
                    }
                }

                impl RilsBehaviour for CounterAgent {
                    fn update(&mut self, _host: GameObject, _dt: f32) {
                        self.ticks += 10;
                    }
                }
            ";

            string tempDir = Path.Combine(Path.GetTempPath(), "rils_hotreload_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            Assert.That(
                RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull),
                Is.True);

            byte[] CompileWithUnityHost(string subName, string source)
            {
                string crateDir = Path.Combine(tempDir, subName);
                string srcDir = Path.Combine(crateDir, "src");
                Directory.CreateDirectory(srcDir);
                string manifestFull = Path.Combine(crateDir, "rils.toml");
                string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);
                string toml =
                    $"[project]\nname = \"hot_reload_agent\"\nsrc = [\"src\"]\n\n" +
                    $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n";
                File.WriteAllText(manifestFull, toml, new UTF8Encoding(false));
                string filePath = Path.Combine(srcDir, "lib.rils");
                File.WriteAllText(filePath, source, new UTF8Encoding(false));
                RilsEditorCompilerSession.CompileEntry(
                    filePath,
                    RilsBytecodePruneSetting.None,
                    out byte[] bytecode,
                    out _,
                    out _);
                return bytecode;
            }

            byte[] v1Bytes = CompileWithUnityHost("v1", v1Source);
            byte[] v2Bytes = CompileWithUnityHost("v2", v2Source);

            const string artifactKey = "hot_reload_counter_test.rilsbc";
            var provider = new MemoryBytecodeProvider(artifactKey, v1Bytes);
            IRilsArtifactProvider? prevProvider = RilsUnityRuntime.CustomArtifactProvider;
            var script = ScriptableObject.CreateInstance<RilsScriptAsset>();
            script.Initialize("Assets/Fake/hot_reload_test.rils", artifactKey, string.Empty, true);
            var schemas = new[]
            {
                new RilsSerializedFieldSchema
                {
                    FieldIndex = 0,
                    Name = "ticks",
                    DisplayName = "Ticks",
                    RilsType = "i32",
                    InnerTypeName = "i32",
                    Kind = RilsSerializedFieldKind.Int,
                },
                new RilsSerializedFieldSchema
                {
                    FieldIndex = 1,
                    Name = "tag",
                    DisplayName = "Tag",
                    RilsType = "string",
                    InnerTypeName = "string",
                    Kind = RilsSerializedFieldKind.String,
                },
            };
            var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
            entry.Initialize(script, "CounterAgent", RilsLifecycleFlags.Update, serializedFields: schemas);

            var go = new GameObject("HotReloadAgentGo");
            try
            {
                RilsUnityRuntime.Shutdown();
                RilsUnityRuntime.CustomArtifactProvider = provider;

                RilsBehaviour behaviour = RilsDragDropAttacher.AttachEntry(go, entry);
                Assert.That(behaviour.EnsureStateCreated(), Is.True);
                // Simulate Start() having completed so Update tick phase is active.
                typeof(RilsBehaviour)
                    .GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(behaviour, null);

                RilsUnityRuntime runtimeV1 = RilsUnityRuntime.Current!;
                Assert.That(runtimeV1, Is.Not.Null);
                Assert.That(runtimeV1.ActiveBehaviourCount, Is.EqualTo(1));
                Assert.That(runtimeV1.ActiveUpdateCount, Is.EqualTo(1));

                // Tick 3 frames with v1 (+1 per frame -> ticks == 3).
                runtimeV1.TickUpdates(0.016f);
                runtimeV1.TickUpdates(0.016f);
                runtimeV1.TickUpdates(0.016f);

                var readTicks = new RilsSerializedFieldValue();
                Assert.That(behaviour.TryReadLiveField(schemas[0], readTicks), Is.True);
                Assert.That(readTicks.LongValue, Is.EqualTo(3));

                // Modify string field live to confirm string state also survives hot reload.
                behaviour.TryWriteLiveField(schemas[1], new RilsSerializedFieldValue
                {
                    Name = "tag",
                    HasOverride = true,
                    StringValue = "live-modified",
                });

                // Swap bytecode to v2 (+10 per frame) and hot-reload in place!
                int genBefore = RilsUnityRuntime.HotReloadGeneration;
                provider.Bytecode = v2Bytes;
                RilsHotReloadResult result = RilsUnityRuntime.HotReloadInPlace();

                Assert.That(result.ReloadedCount, Is.EqualTo(1));
                Assert.That(result.PreservedStateCount, Is.EqualTo(1));
                Assert.That(result.FailedCount, Is.EqualTo(0));
                Assert.That(RilsUnityRuntime.HotReloadGeneration, Is.EqualTo(genBefore + 1));

                // Immediately after hot-reload, live state must still be ticks==3 and tag=="live-modified".
                Assert.That(behaviour.TryReadLiveField(schemas[0], readTicks), Is.True);
                Assert.That(readTicks.LongValue, Is.EqualTo(3));
                var readTag = new RilsSerializedFieldValue();
                Assert.That(behaviour.TryReadLiveField(schemas[1], readTag), Is.True);
                Assert.That(readTag.StringValue, Is.EqualTo("live-modified"));

                // Tick 1 frame with v2 -> 3 + 10 == 13!
                RilsUnityRuntime runtimeV2 = RilsUnityRuntime.Current!;
                Assert.That(runtimeV2.ActiveUpdateCount, Is.EqualTo(1));
                runtimeV2.TickUpdates(0.016f);
                Assert.That(runtimeV2.LastUpdateMs, Is.GreaterThanOrEqualTo(0.0));

                Assert.That(behaviour.TryReadLiveField(schemas[0], readTicks), Is.True);
                Assert.That(readTicks.LongValue, Is.EqualTo(13));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                RilsUnityRuntime.Shutdown();
                RilsUnityRuntime.CustomArtifactProvider = prevProvider;
                UnityEngine.Object.DestroyImmediate(entry);
                UnityEngine.Object.DestroyImmediate(script);
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void DashboardAndSettingsUiToolkitWindowsBuildCleanly()
        {
            var dashboard = ScriptableObject.CreateInstance<RilsDashboardWindow>();
            var settings = ScriptableObject.CreateInstance<RilsSettingsWindow>();
            try
            {
                dashboard.CreateGUI();
                Assert.That(dashboard.rootVisualElement.childCount, Is.GreaterThan(0));
                Assert.That(dashboard.rootVisualElement.ClassListContains("rils-root"), Is.True);

                settings.CreateGUI();
                Assert.That(settings.rootVisualElement.childCount, Is.GreaterThan(0));
                Assert.That(settings.rootVisualElement.ClassListContains("rils-root"), Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(dashboard);
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void SerializableAttributeRequiresDefaultAndPrivateFieldsSkipByDefault()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "rils_scan_default_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, "sample.rils");
            try
            {
                const string src = @"
                    pub struct PlainBehaviour {
                        internal_flag: bool,
                        pub exposed: i32,
                        #[unity(skip)]
                        pub skipped_pub: i32,
                        #[unity(serialize)]
                        forced_priv: f32,
                    }
                    impl RilsBehaviour for PlainBehaviour {}

                    #[unity(serializable)]
                    pub struct BadNested {
                        pub x: i32,
                    }

                    #[unity(serializable)]
                    pub struct MissingDefaultBehaviour {
                        pub nested: BadNested,
                    }
                    impl RilsBehaviour for MissingDefaultBehaviour {}

                    #[unity(serializable)]
                    #[derive(Default)]
                    pub struct GoodBehaviour {
                        pub speed: f32,
                        hidden_timer: f32,
                    }
                    impl RilsBehaviour for GoodBehaviour {}
                ";
                File.WriteAllText(filePath, src, new UTF8Encoding(false));

                var entries = RilsBehaviourSourceScanner.DiscoverStandaloneScriptMetadata(filePath);

                var plain = entries.Single(e => e.EntryId == "PlainBehaviour");
                Assert.That(plain.MissingDefaultTypes, Is.Empty);
                var plainFieldNames = plain.SerializedFields.Select(f => f.Name).ToArray();
                Assert.That(plainFieldNames, Is.EqualTo(new[] { "exposed", "forced_priv" }));

                var missing = entries.Single(e => e.EntryId == "MissingDefaultBehaviour");
                Assert.That(missing.MissingDefaultTypes, Does.Contain("MissingDefaultBehaviour"));
                Assert.That(missing.MissingDefaultTypes, Does.Contain("BadNested"));

                var good = entries.Single(e => e.EntryId == "GoodBehaviour");
                Assert.That(good.MissingDefaultTypes, Is.Empty);
                Assert.That(good.SerializedFields.Select(f => f.Name).ToArray(), Is.EqualTo(new[] { "speed" }));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void StickyCompileErrorsPersistAcrossDomainReloadBlockPlayModeAndClearOnFix()
        {
            string unique = $"_TmpStickyErr_{Guid.NewGuid():N}";
            string rootAssetDir = $"Assets/{unique}";
            string crateAssetDir = $"{rootAssetDir}/sticky_err_crate";
            string manifestAssetPath = $"{crateAssetDir}/rils.toml";
            string libAssetPath = $"{crateAssetDir}/src/lib.rils";
            string manifestFull = RilsProjectManifest.ResolveAssetFullPath(manifestAssetPath);
            string libFull = RilsProjectManifest.ResolveAssetFullPath(libAssetPath);

            Assert.That(RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull), Is.True);
            string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);

            bool prevBlock = RilsProjectSettings.instance.BlockPlayModeOnCompileErrors;
            bool prevBuildOnPlay = RilsProjectSettings.instance.BuildOnPlayMode;
            bool prevIgnoreLogs = LogAssert.ignoreFailingMessages;
            string storePath = RilsCompileErrorStore.StoreFullPath;
            string? previousStoreJson = File.Exists(storePath) ? File.ReadAllText(storePath, new UTF8Encoding(false)) : null;

            try
            {
                LogAssert.ignoreFailingMessages = true;
                RilsCompileErrorStore.ClearAll();
                RilsProjectSettings.instance.BlockPlayModeOnCompileErrors = true;
                RilsProjectSettings.instance.BuildOnPlayMode = false;

                Directory.CreateDirectory(Path.GetDirectoryName(libFull)!);
                var utf8 = new UTF8Encoding(false);
                File.WriteAllText(
                    manifestFull,
                    $"[project]\nname = \"sticky_err_crate\"\nsrc = [\"src\"]\n\n" +
                    $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n",
                    utf8);
                File.WriteAllText(
                    libFull,
                    "use unity_engine::*;\n" +
                    "#[derive(Default)]\n" +
                    "pub struct BrokenAgent {}\n" +
                    "impl RilsBehaviour for BrokenAgent {\n" +
                    "    fn start(&mut self, _host: GameObject) {\n" +
                    "        let bad: i32 = \"not_an_int\";\n" +
                    "    }\n" +
                    "}\n",
                    utf8);

                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var projectAsset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(manifestAssetPath);
                Assert.That(projectAsset, Is.Not.Null);

                // 1. Compile broken crate and verify compile error is recorded persistently.
                RilsCrateBuildRecord failRec = RilsCrateBuildPipeline.BuildProjectCrate(
                    projectAsset!,
                    RilsBytecodePruneSetting.None);
                Assert.That(failRec.Succeeded, Is.False);
                Assert.That(RilsCompileErrorStore.HasErrors, Is.True);
                Assert.That(RilsCompileErrorStore.TryGetError(manifestAssetPath, out RilsCompileErrorEntry err), Is.True);
                Assert.That(err.Line, Is.EqualTo(6));
                StringAssert.Contains("lib.rils", err.FormattedMessage);

                // 2. Simulate Domain Reload: reset in-memory store and confirm disk persistence + Play Mode gate.
                RilsCompileErrorStore.ResetInMemoryForTests();
                Assert.That(RilsCompileErrorStore.HasErrors, Is.True);
                Assert.That(
                    RilsCrateBuildPipeline.TryGetBuildRecord("sticky_err_crate.rilsbc", out RilsCrateBuildRecord rec),
                    Is.True);
                Assert.That(rec.Succeeded, Is.False);
                Assert.That(rec.ErrorLine, Is.EqualTo(6));

                // Play Mode gate blocks entry from persisted store.
                Assert.That(RilsCrateBuildPipeline.EvaluatePlayModeGate(out string blockReason), Is.True);
                StringAssert.Contains("All Rils compiler errors have to be fixed", blockReason);

                // 3. Fix the Rils source and recompile: sticky error clears automatically and unblocks Play Mode!
                File.WriteAllText(
                    libFull,
                    "use unity_engine::*;\n" +
                    "#[derive(Default)]\n" +
                    "pub struct BrokenAgent {}\n" +
                    "impl RilsBehaviour for BrokenAgent {\n" +
                    "    fn start(&mut self, _host: GameObject) {\n" +
                    "        let ok: i32 = 42;\n" +
                    "        let _ = ok;\n" +
                    "    }\n" +
                    "}\n",
                    utf8);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                RilsCrateBuildRecord okRec = RilsCrateBuildPipeline.BuildProjectCrate(
                    projectAsset!,
                    RilsBytecodePruneSetting.None);
                Assert.That(okRec.Succeeded, Is.True);
                Assert.That(RilsCompileErrorStore.TryGetError(manifestAssetPath, out _), Is.False);
                Assert.That(RilsCrateBuildPipeline.EvaluatePlayModeGate(out _), Is.False);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = prevIgnoreLogs;
                RilsProjectSettings.instance.BlockPlayModeOnCompileErrors = prevBlock;
                RilsProjectSettings.instance.BuildOnPlayMode = prevBuildOnPlay;
                RilsCompileErrorStore.ClearAll();
                if (previousStoreJson != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
                    File.WriteAllText(storePath, previousStoreJson, new UTF8Encoding(false));
                }
                RilsCompileErrorStore.ResetInMemoryForTests();
                if (AssetDatabase.IsValidFolder(rootAssetDir))
                {
                    AssetDatabase.DeleteAsset(rootAssetDir);
                    AssetDatabase.Refresh();
                }
            }
        }

        [Test]
        public void HotReloadSchemaEvolution_InsertsReordersDeletesFieldsPreservesPrivateStructsVecEnumsAndHandles()
        {
            const string v1Source = @"
                use unity_engine::*;

                #[derive(Default)]
                pub struct Example {
                    pub hp: i32,
                    pub name: string,
                }

                #[derive(Default)]
                pub enum Mode {
                    #[default]
                    Idle,
                    Active { speed: f32, tag: string },
                }

                #[derive(Default)]
                pub struct EvolutionAgent {
                    pub ticks: i32,
                    pub old_removed: i32,
                    pub changed_type: i32,
                    secret_counter: i32,
                    example: Example,
                    items: Vec<Example>,
                    mode: Mode,
                    target: Option<GameObject>,
                }

                impl RilsBehaviour for EvolutionAgent {
                    fn update(&mut self, host: GameObject, _dt: f32) {
                        self.ticks = 7;
                        self.old_removed = 99;
                        self.changed_type = 123;
                        self.secret_counter = 42;
                        self.example = Example { hp: 88, name: ""hero"".to_string() };
                        self.items = vec![
                            Example { hp: 11, name: ""a"".to_string() },
                            Example { hp: 22, name: ""b"".to_string() },
                        ];
                        self.mode = Mode::Active { speed: 5.5, tag: ""run"".to_string() };
                        self.target = Some(host);
                    }
                }
            ";

            // v2:
            // - Example: inserts `armor` at index 0, swaps `name`/`hp`, appends `crit` (custom Default)
            // - Mode: inserts `Paused` at index 0 (shifting `Active` 1 -> 2), reorders/adds `boost` in `Active`
            // - EvolutionAgent: inserts `inserted_first` at index 0, deletes `old_removed`,
            //   changes `changed_type` from i32 -> string, and shuffles field order!
            const string v2Source = @"
                use unity_engine::*;

                pub struct Example {
                    pub armor: i32,
                    pub name: string,
                    pub hp: i32,
                    pub crit: f32,
                }

                impl Default for Example {
                    fn default() -> Example {
                        Example { armor: 5, name: """".to_string(), hp: 0, crit: 1.5 }
                    }
                }

                #[derive(Default)]
                pub enum Mode {
                    #[default]
                    Paused,
                    Idle,
                    Active { boost: i32, tag: string, speed: f32 },
                }

                pub struct EvolutionAgent {
                    pub inserted_first: i32,
                    pub verify_code: i32,
                    target: Option<GameObject>,
                    mode: Mode,
                    items: Vec<Example>,
                    example: Example,
                    secret_counter: i32,
                    pub changed_type: string,
                    pub ticks: i32,
                }

                impl Default for EvolutionAgent {
                    fn default() -> EvolutionAgent {
                        EvolutionAgent {
                            inserted_first: 777,
                            verify_code: 0,
                            target: None,
                            mode: Mode::Paused,
                            items: Vec::new(),
                            example: Example::default(),
                            secret_counter: 0,
                            changed_type: ""reset"".to_string(),
                            ticks: 0,
                        }
                    }
                }

                impl RilsBehaviour for EvolutionAgent {
                    fn update(&mut self, host: GameObject, _dt: f32) {
                        let mut ok: i32 = 1;
                        if self.inserted_first != 777 { ok = -1; }
                        if self.ticks != 7 { ok = -2; }
                        if self.secret_counter != 42 { ok = -3; }
                        if self.changed_type != ""reset"" { ok = -4; }
                        if self.example.armor != 5 || self.example.hp != 88 || self.example.name != ""hero"" || self.example.crit != 1.5 {
                            ok = -5;
                        }
                        if self.items.len() != 2 { ok = -6; }
                        else if self.items[0].hp != 11 || self.items[0].name != ""a"" || self.items[0].armor != 5 { ok = -7; }
                        else if self.items[1].hp != 22 || self.items[1].name != ""b"" || self.items[1].crit != 1.5 { ok = -8; }

                        match &self.mode {
                            Mode::Active { boost, tag, speed } => {
                                if *boost != 0 || tag != ""run"" || *speed != 5.5 { ok = -9; }
                            }
                            _ => { ok = -10; }
                        }

                        match &self.target {
                            Some(go) => {
                                if *go != host { ok = -11; }
                            }
                            None => { ok = -12; }
                        }

                        self.verify_code = ok;
                    }
                }
            ";

            string tempDir = Path.Combine(Path.GetTempPath(), "rils_schema_evo_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            Assert.That(
                RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull),
                Is.True);

            byte[] CompileCrate(string subName, string source)
            {
                string crateDir = Path.Combine(tempDir, subName);
                string srcDir = Path.Combine(crateDir, "src");
                Directory.CreateDirectory(srcDir);
                string manifestFull = Path.Combine(crateDir, "rils.toml");
                string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);
                string toml =
                    $"[project]\nname = \"schema_evo_crate\"\nsrc = [\"src\"]\n\n" +
                    $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n";
                File.WriteAllText(manifestFull, toml, new UTF8Encoding(false));
                string filePath = Path.Combine(srcDir, "lib.rils");
                File.WriteAllText(filePath, source, new UTF8Encoding(false));
                RilsEditorCompilerSession.CompileEntry(
                    filePath,
                    RilsBytecodePruneSetting.None,
                    out byte[] bytecode,
                    out _,
                    out _);
                return bytecode;
            }

            byte[] v1Bytes = CompileCrate("v1", v1Source);
            byte[] v2Bytes = CompileCrate("v2", v2Source);

            const string artifactKey = "schema_evo_test.rilsbc";
            var provider = new MemoryBytecodeProvider(artifactKey, v1Bytes);
            IRilsArtifactProvider? prevProvider = RilsUnityRuntime.CustomArtifactProvider;
            var script = ScriptableObject.CreateInstance<RilsScriptAsset>();
            script.Initialize("Assets/Fake/schema_evo.rils", artifactKey, string.Empty, true);
            // Intentionally give ONLY stale v1 serialized field schema (no private fields, old indices)
            // to prove migration uses live VM schemas rather than stale AssetImporter indices.
            var staleV1Schemas = new[]
            {
                new RilsSerializedFieldSchema
                {
                    FieldIndex = 0,
                    Name = "ticks",
                    DisplayName = "Ticks",
                    RilsType = "i32",
                    InnerTypeName = "i32",
                    Kind = RilsSerializedFieldKind.Int,
                },
            };
            var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
            entry.Initialize(script, "EvolutionAgent", RilsLifecycleFlags.Update, serializedFields: staleV1Schemas);

            var go = new GameObject("SchemaEvoGo");
            try
            {
                RilsUnityRuntime.Shutdown();
                RilsUnityRuntime.CustomArtifactProvider = provider;

                RilsBehaviour behaviour = RilsDragDropAttacher.AttachEntry(go, entry);
                Assert.That(behaviour.EnsureStateCreated(), Is.True);
                typeof(RilsBehaviour)
                    .GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(behaviour, null);

                // Tick 1 frame in v1 to populate all public + private fields, nested Example, Vec<Example>, Mode::Active, and GameObject handle.
                RilsUnityRuntime.Current!.TickUpdates(0.016f);

                // Swap to v2 and hot-reload without updating `entry.SerializedFields`!
                provider.Bytecode = v2Bytes;
                RilsHotReloadResult result = RilsUnityRuntime.HotReloadInPlace();
                Assert.That(result.FailedCount, Is.EqualTo(0), result.ErrorMessage);
                Assert.That(result.ReloadedCount, Is.EqualTo(1));
                Assert.That(result.PreservedStateCount, Is.EqualTo(1));

                // Tick 1 frame in v2 so v2::update validates every migrated field in live VM memory!
                RilsUnityRuntime.Current!.TickUpdates(0.016f);

                // Read `verify_code` (field index 1 in v2) directly from the live VM state!
                RilsValue verifyVal = behaviour.State!.GetPath(
                    new[] { RilsPathSegment.Field(1) },
                    out _,
                    out _,
                    out _);
                Assert.That(verifyVal.AsI32(), Is.EqualTo(1), "v2 migration verification failed with error code");
            }
            finally
            {
                RilsUnityRuntime.Shutdown();
                RilsUnityRuntime.CustomArtifactProvider = prevProvider;
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(entry);
                UnityEngine.Object.DestroyImmediate(script);
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void HotReloadPreservesEventBusSubscriptionsForBothRilsAndCSharp()
        {
            const string v1Source = @"
                use unity_engine::*;
                use rils_for_unity::events;

                #[derive(Default)]
                pub struct PingEvent {
                    pub value: i32,
                }

                #[derive(Default)]
                pub struct DamageEvent {
                    pub amount: i32,
                }

                #[derive(Default)]
                pub struct EventListenerAgent {
                    pub total: i32,
                }

                impl RilsBehaviour for EventListenerAgent {
                    fn start(&mut self, host: GameObject) {
                        events::subscribe::<PingEvent>(host);
                        events::subscribe::<DamageEvent>(host);
                    }
                }

                impl OnEvent<PingEvent> for EventListenerAgent {
                    fn on_event(&mut self, _host: GameObject, ev: &PingEvent) {
                        self.total += ev.value;
                    }
                }

                impl OnEvent<DamageEvent> for EventListenerAgent {
                    fn on_event(&mut self, _host: GameObject, ev: &DamageEvent) {
                        self.total += ev.amount;
                    }
                }
            ";

            const string v2Source = @"
                use unity_engine::*;
                use rils_for_unity::events;

                #[derive(Default)]
                pub struct PingEvent {
                    pub value: i32,
                }

                #[derive(Default)]
                pub struct DamageEvent {
                    pub amount: i32,
                }

                #[derive(Default)]
                pub struct EventListenerAgent {
                    pub total: i32,
                }

                impl RilsBehaviour for EventListenerAgent {
                    fn start(&mut self, host: GameObject) {
                        events::subscribe::<PingEvent>(host);
                        events::subscribe::<DamageEvent>(host);
                    }
                }

                impl OnEvent<PingEvent> for EventListenerAgent {
                    fn on_event(&mut self, _host: GameObject, ev: &PingEvent) {
                        self.total += ev.value * 10;
                    }
                }

                impl OnEvent<DamageEvent> for EventListenerAgent {
                    fn on_event(&mut self, _host: GameObject, ev: &DamageEvent) {
                        self.total += ev.amount * 2;
                    }
                }
            ";

            string tempDir = Path.Combine(Path.GetTempPath(), "rils_evbus_hr_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            Assert.That(
                RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull),
                Is.True);

            byte[] CompileCrate(string subName, string source)
            {
                string crateDir = Path.Combine(tempDir, subName);
                string srcDir = Path.Combine(crateDir, "src");
                Directory.CreateDirectory(srcDir);
                string manifestFull = Path.Combine(crateDir, "rils.toml");
                string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);
                string toml =
                    $"[project]\nname = \"ev_hr_crate\"\nsrc = [\"src\"]\n\n" +
                    $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n";
                File.WriteAllText(manifestFull, toml, new UTF8Encoding(false));
                string filePath = Path.Combine(srcDir, "lib.rils");
                File.WriteAllText(filePath, source, new UTF8Encoding(false));
                RilsEditorCompilerSession.CompileEntry(
                    filePath,
                    RilsBytecodePruneSetting.None,
                    out byte[] bytecode,
                    out _,
                    out _);
                return bytecode;
            }

            byte[] v1Bytes = CompileCrate("v1", v1Source);
            byte[] v2Bytes = CompileCrate("v2", v2Source);

            const string artifactKey = "ev_hr_test.rilsbc";
            var provider = new MemoryBytecodeProvider(artifactKey, v1Bytes);
            IRilsArtifactProvider? prevProvider = RilsUnityRuntime.CustomArtifactProvider;
            var script = ScriptableObject.CreateInstance<RilsScriptAsset>();
            script.Initialize("Assets/Fake/ev_hr.rils", artifactKey, string.Empty, true);
            var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
            entry.Initialize(script, "EventListenerAgent", RilsLifecycleFlags.Start);

            var go = new GameObject("EvHrGo");
            int csPingSum = 0;
            int csDamageSum = 0;
            RilsRawEventHandler csPingHandler = (in RilsEventView view) => csPingSum += view.GetI32("value");
            RilsRawEventHandler csDamageHandler = (in RilsEventView view) => csDamageSum += view.GetI32("amount");

            try
            {
                RilsUnityRuntime.Shutdown();
                RilsUnityRuntime.CustomArtifactProvider = provider;

                RilsBehaviour behaviour = RilsDragDropAttacher.AttachEntry(go, entry);
                Assert.That(behaviour.EnsureStateCreated(), Is.True);
                typeof(RilsBehaviour)
                    .GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(behaviour, null);

                RilsEventBus.SubscribeRaw("PingEvent", csPingHandler);
                RilsEventBus.SubscribeRaw("DamageEvent", csDamageHandler);

                // Emit in v1: total = 3 + 5 = 8; csPingSum = 3; csDamageSum = 5
                RilsEventBus.BroadcastRaw("PingEvent", b => b.Set("value", 3));
                RilsEventBus.BroadcastRaw("DamageEvent", b => b.Set("amount", 5));

                RilsValue totalV1 = behaviour.State!.GetPath(new[] { RilsPathSegment.Field(0) }, out _, out _, out _);
                Assert.That(totalV1.AsI32(), Is.EqualTo(8));
                Assert.That(csPingSum, Is.EqualTo(3));
                Assert.That(csDamageSum, Is.EqualTo(5));

                // Hot-reload to v2 WITHOUT re-running Start()!
                RilsDapServer? dapBefore = RilsUnityRuntime.Current?.DapServer;
                provider.Bytecode = v2Bytes;
                RilsHotReloadResult hr = RilsUnityRuntime.HotReloadInPlace();
                Assert.That(hr.FailedCount, Is.EqualTo(0), hr.ErrorMessage);
                Assert.That(hr.ReloadedCount, Is.EqualTo(1));
                Assert.That(RilsUnityRuntime.Current?.DapServer, Is.SameAs(dapBefore));

                // Emit again in v2: total = 8 + (4 * 10) + (6 * 2) = 60; csPingSum = 7; csDamageSum = 11
                RilsEventBus.BroadcastRaw("PingEvent", b => b.Set("value", 4));
                RilsEventBus.BroadcastRaw("DamageEvent", b => b.Set("amount", 6));

                RilsValue totalV2 = behaviour.State!.GetPath(new[] { RilsPathSegment.Field(0) }, out _, out _, out _);
                Assert.That(totalV2.AsI32(), Is.EqualTo(60));
                Assert.That(csPingSum, Is.EqualTo(7));
                Assert.That(csDamageSum, Is.EqualTo(11));
            }
            finally
            {
                RilsEventBus.UnsubscribeRaw("PingEvent", csPingHandler);
                RilsEventBus.UnsubscribeRaw("DamageEvent", csDamageHandler);
                RilsUnityRuntime.Shutdown();
                RilsUnityRuntime.CustomArtifactProvider = prevProvider;
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(entry);
                UnityEngine.Object.DestroyImmediate(script);
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void TopologicalLayersOrderDagDependenciesBeforeDependentsAndHandleCycles()
        {
            var dagNodes = new[]
            {
                new RilsCrateDependencyNode("feat_b", new[] { "sys_a", "sys_b", "core" }),
                new RilsCrateDependencyNode("feat_a", new[] { "sys_a", "core" }),
                new RilsCrateDependencyNode("sys_b", new[] { "core" }),
                new RilsCrateDependencyNode("sys_a", new[] { "core" }),
                new RilsCrateDependencyNode("core", Array.Empty<string>()),
                new RilsCrateDependencyNode("script:standalone", Array.Empty<string>()),
            };

            var layers = RilsCrateBuildPipeline.ComputeTopologicalLayers(dagNodes);
            Assert.That(layers.Count, Is.EqualTo(3));
            Assert.That(layers[0], Is.EqualTo(new[] { "core", "script:standalone" }));
            Assert.That(layers[1], Is.EqualTo(new[] { "sys_a", "sys_b" }));
            Assert.That(layers[2], Is.EqualTo(new[] { "feat_a", "feat_b" }));

            var cyclicNodes = new[]
            {
                new RilsCrateDependencyNode("cycle_b", new[] { "cycle_a", "root" }),
                new RilsCrateDependencyNode("cycle_a", new[] { "cycle_b" }),
                new RilsCrateDependencyNode("root", Array.Empty<string>()),
            };

            var cyclicLayers = RilsCrateBuildPipeline.ComputeTopologicalLayers(cyclicNodes);
            Assert.That(cyclicLayers.Count, Is.EqualTo(2));
            Assert.That(cyclicLayers[0], Is.EqualTo(new[] { "root" }));
            Assert.That(cyclicLayers[1], Is.EqualTo(new[] { "cycle_a", "cycle_b" }));
        }

        [Test]
        public void BuildPassCrateCacheScansEachCrateOnceAndDetectsOwnAndDependencyEdits()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "rils_fp_cache_test_" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            try
            {
                string WriteCrate(string name, string[] deps, string body)
                {
                    string crateDir = Path.Combine(tempDir, name);
                    string srcDir = Path.Combine(crateDir, "src");
                    Directory.CreateDirectory(srcDir);
                    var sb = new StringBuilder();
                    sb.AppendLine("[project]");
                    sb.Append("name = \"").Append(name).AppendLine("\"");
                    sb.AppendLine("src = [\"src\"]");
                    foreach (string dep in deps)
                    {
                        sb.AppendLine();
                        sb.Append("[dependencies.").Append(dep).AppendLine("]");
                        sb.Append("path = \"../").Append(dep).AppendLine("\"");
                    }
                    string manifest = Path.Combine(crateDir, "rils.toml");
                    File.WriteAllText(manifest, sb.ToString(), utf8);
                    File.WriteAllText(Path.Combine(srcDir, "lib.rils"), body, utf8);
                    return manifest;
                }

                string coreManifest = WriteCrate("core", Array.Empty<string>(), "pub fn c() -> i32 { 1 }\n");
                string sysAManifest = WriteCrate("sys_a", new[] { "core" }, "pub fn a() -> i32 { 2 }\n");
                string sysBManifest = WriteCrate("sys_b", new[] { "core" }, "pub fn b() -> i32 { 3 }\n");
                string featManifest = WriteCrate("feat", new[] { "sys_a", "sys_b", "core" }, "pub fn f() -> i32 { 4 }\n");

                string[] manifests = { coreManifest, sysAManifest, sysBManifest, featManifest };
                string[] entries = manifests.Select(m => Path.Combine(Path.GetDirectoryName(m)!, "src", "lib.rils")).ToArray();

                string[] ComputeAll(out int scanCount)
                {
                    var cache = new RilsBuildPassCrateCache();
                    var fps = new string[manifests.Length];
                    for (int i = 0; i < manifests.Length; i++)
                    {
                        fps[i] = RilsCrateBuildPipeline.ComputeInputFingerprint(
                            tempDir,
                            entries[i],
                            manifests[i],
                            RilsBytecodePruneSetting.None,
                            RilsGenericPolicy.PreferTypeErased,
                            isDynamicCrate: true,
                            precomputedManifestSignature: "sig-v1",
                            crateCache: cache);
                    }
                    scanCount = cache.ManifestScanCount;
                    return fps;
                }

                string[] pass1 = ComputeAll(out int scans1);
                Assert.That(scans1, Is.EqualTo(4), "Each crate manifest + directory must be scanned once per build pass (O(N)).");
                StringAssert.StartsWith("v8|", pass1[3]);

                string[] pass2 = ComputeAll(out int scans2);
                Assert.That(scans2, Is.EqualTo(4));
                Assert.That(pass2, Is.EqualTo(pass1));

                // Edit leaf crate only -> only feat fingerprint changes.
                File.WriteAllText(entries[3], "pub fn f() -> i32 { 400 }\n", utf8);
                string[] pass3 = ComputeAll(out _);
                Assert.That(pass3[0], Is.EqualTo(pass1[0]));
                Assert.That(pass3[1], Is.EqualTo(pass1[1]));
                Assert.That(pass3[2], Is.EqualTo(pass1[2]));
                Assert.That(pass3[3], Is.Not.EqualTo(pass1[3]));

                // Edit core crate -> all transitive dependents invalidate.
                File.WriteAllText(entries[0], "pub fn c() -> i32 { 1000 }\n", utf8);
                string[] pass4 = ComputeAll(out _);
                Assert.That(pass4[0], Is.Not.EqualTo(pass3[0]));
                Assert.That(pass4[1], Is.Not.EqualTo(pass3[1]));
                Assert.That(pass4[2], Is.Not.EqualTo(pass3[2]));
                Assert.That(pass4[3], Is.Not.EqualTo(pass3[3]));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void CompilerSessionReclaimsWorkerRuntimesOnBulkRecycleAndExplicitRelease()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "rils_reclaim_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(tempDir, "src"));
            var utf8 = new UTF8Encoding(false);
            try
            {
                Assert.That(
                    RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull),
                    Is.True);
                string manifestFull = Path.Combine(tempDir, "rils.toml");
                string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);
                File.WriteAllText(
                    manifestFull,
                    $"[project]\nname = \"reclaim_probe\"\nsrc = [\"src\"]\n\n" +
                    $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n",
                    utf8);
                string entryFull = Path.Combine(tempDir, "src", "lib.rils");
                File.WriteAllText(entryFull, "pub fn answer() -> i32 { 42 }\n", utf8);

                RilsEditorCompilerSession.ReleaseIdleWorkerRuntimes();
                Assert.That(RilsEditorCompilerSession.ActiveWorkerRuntimeCount, Is.EqualTo(0));

                // Warm compile (recycleRuntimeAfterJob: false) retains 1 warm worker runtime.
                var warmReq = new[]
                {
                    new RilsBatchCompileRequest(
                        entryFull,
                        "reclaim_probe.rilsbc",
                        RilsBytecodePruneSetting.None,
                        isDynamicCrate: true,
                        collectBehaviourEntries: false,
                        recycleRuntimeAfterJob: false),
                };
                RilsBatchCompileResult[] warmRes = RilsEditorCompilerSession.CompileBatch(warmReq);
                Assert.That(warmRes[0].Succeeded, Is.True, warmRes[0].Error?.ToString());
                Assert.That(warmRes[0].Bytecode.Length, Is.GreaterThan(0));
                Assert.That(RilsEditorCompilerSession.ActiveWorkerRuntimeCount, Is.GreaterThanOrEqualTo(1));

                // Explicit release disposes all worker runtimes cleanly on their owning threads.
                RilsEditorCompilerSession.ReleaseIdleWorkerRuntimes();
                Assert.That(RilsEditorCompilerSession.ActiveWorkerRuntimeCount, Is.EqualTo(0));

                // Bulk-style compile (recycleRuntimeAfterJob: true) leaves 0 retained runtimes immediately.
                var bulkReq = new[]
                {
                    new RilsBatchCompileRequest(
                        entryFull,
                        "reclaim_probe.rilsbc",
                        RilsBytecodePruneSetting.None,
                        isDynamicCrate: true,
                        collectBehaviourEntries: false,
                        recycleRuntimeAfterJob: true),
                };
                RilsBatchCompileResult[] bulkRes = RilsEditorCompilerSession.CompileBatch(bulkReq);
                Assert.That(bulkRes[0].Succeeded, Is.True, bulkRes[0].Error?.ToString());
                Assert.That(bulkRes[0].Bytecode.Length, Is.GreaterThan(0));
                Assert.That(RilsEditorCompilerSession.ActiveWorkerRuntimeCount, Is.EqualTo(0));

                // Subsequent warm compile seamlessly recreates the worker runtime.
                RilsBatchCompileResult[] afterRes = RilsEditorCompilerSession.CompileBatch(warmReq);
                Assert.That(afterRes[0].Succeeded, Is.True, afterRes[0].Error?.ToString());
                Assert.That(RilsEditorCompilerSession.ActiveWorkerRuntimeCount, Is.GreaterThanOrEqualTo(1));
            }
            finally
            {
                RilsEditorCompilerSession.ReleaseIdleWorkerRuntimes();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void SourceScannerCachesUnchangedFilesInvalidatesOnEditAndSkipsDepsForPureLibraryCrates()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "rils_scan_cache_test_" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            try
            {
                string WriteCrate(string name, string[] deps, string libSource)
                {
                    string crateDir = Path.Combine(tempDir, name);
                    string srcDir = Path.Combine(crateDir, "src");
                    Directory.CreateDirectory(srcDir);
                    var sb = new StringBuilder();
                    sb.AppendLine("[project]");
                    sb.Append("name = \"").Append(name).AppendLine("\"");
                    sb.AppendLine("src = [\"src\"]");
                    foreach (string dep in deps)
                    {
                        sb.AppendLine();
                        sb.Append("[dependencies.").Append(dep).AppendLine("]");
                        sb.Append("path = \"../").Append(dep).AppendLine("\"");
                    }
                    string manifest = Path.Combine(crateDir, "rils.toml");
                    File.WriteAllText(manifest, sb.ToString(), utf8);
                    File.WriteAllText(Path.Combine(srcDir, "lib.rils"), libSource, utf8);
                    return manifest;
                }

                string coreManifest = WriteCrate(
                    "scan_core",
                    Array.Empty<string>(),
                    "#[derive(Default)]\n#[unity(serializable)]\npub struct CoreStats {\n    pub hp: i32,\n}\n");
                string pureLibManifest = WriteCrate(
                    "scan_pure_lib",
                    new[] { "scan_core" },
                    "pub fn helper(x: i32) -> i32 { x + 1 }\n");
                string featManifest = WriteCrate(
                    "scan_feat",
                    new[] { "scan_core" },
                    "use scan_core::CoreStats;\n#[derive(Default)]\npub struct FeatAgent {\n    pub stats: CoreStats,\n}\nimpl RilsBehaviour for FeatAgent {}\n");

                string coreLib = Path.Combine(Path.GetDirectoryName(coreManifest)!, "src", "lib.rils");
                string pureLibEntry = Path.Combine(Path.GetDirectoryName(pureLibManifest)!, "src", "lib.rils");
                string featLib = Path.Combine(Path.GetDirectoryName(featManifest)!, "src", "lib.rils");

                RilsBehaviourSourceScanner.ClearScanCache();

                // 1. Pure library crate (0 RilsBehaviour entries) must NOT scan dependency crates.
                var pureEntries = RilsBehaviourSourceScanner.DiscoverCrateBehaviourMetadata(pureLibEntry, pureLibManifest);
                Assert.That(pureEntries, Is.Empty);
                Assert.That(RilsBehaviourSourceScanner.FileScanCacheMisses, Is.EqualTo(1));

                // 2. First scan of entry crate parses feat + core (2 new misses).
                var entries1 = RilsBehaviourSourceScanner.DiscoverCrateBehaviourMetadata(featLib, featManifest);
                Assert.That(entries1.Count, Is.EqualTo(1));
                Assert.That(entries1[0].EntryId, Is.EqualTo("FeatAgent"));
                Assert.That(entries1[0].SerializedFields.Select(f => f.Name).ToArray(), Is.EqualTo(new[] { "stats" }));
                Assert.That(entries1[0].NestedStructs.Count, Is.EqualTo(1));
                Assert.That(entries1[0].NestedStructs[0].Fields.Select(f => f.Name).ToArray(), Is.EqualTo(new[] { "hp" }));
                long missesAfterFirst = RilsBehaviourSourceScanner.FileScanCacheMisses;
                Assert.That(missesAfterFirst, Is.EqualTo(3));

                // 3. Second scan with no edits -> 0 new misses, 2 cache hits (feat + core).
                long hitsBeforeSecond = RilsBehaviourSourceScanner.FileScanCacheHits;
                var entries2 = RilsBehaviourSourceScanner.DiscoverCrateBehaviourMetadata(featLib, featManifest);
                Assert.That(RilsBehaviourSourceScanner.FileScanCacheMisses, Is.EqualTo(missesAfterFirst));
                Assert.That(RilsBehaviourSourceScanner.FileScanCacheHits, Is.EqualTo(hitsBeforeSecond + 2));
                Assert.That(entries2[0].NestedStructs[0].Fields.Select(f => f.Name).ToArray(), Is.EqualTo(new[] { "hp" }));

                // 4. Edit leaf crate only -> ONLY 1 new miss; core stays cached.
                File.WriteAllText(
                    featLib,
                    "use scan_core::CoreStats;\n#[derive(Default)]\npub struct FeatAgent {\n    pub stats: CoreStats,\n    pub bonus: f32,\n}\nimpl RilsBehaviour for FeatAgent {}\n",
                    utf8);
                var entries3 = RilsBehaviourSourceScanner.DiscoverCrateBehaviourMetadata(featLib, featManifest);
                Assert.That(RilsBehaviourSourceScanner.FileScanCacheMisses, Is.EqualTo(missesAfterFirst + 1));
                Assert.That(entries3[0].SerializedFields.Select(f => f.Name).ToArray(), Is.EqualTo(new[] { "stats", "bonus" }));

                // 5. Edit core crate only -> ONLY 1 new miss; feat stays cached and picks up new CoreStats field.
                File.WriteAllText(
                    coreLib,
                    "#[derive(Default)]\n#[unity(serializable)]\npub struct CoreStats {\n    pub hp: i32,\n    pub mp: i32,\n}\n",
                    utf8);
                var entries4 = RilsBehaviourSourceScanner.DiscoverCrateBehaviourMetadata(featLib, featManifest);
                Assert.That(RilsBehaviourSourceScanner.FileScanCacheMisses, Is.EqualTo(missesAfterFirst + 2));
                Assert.That(entries4[0].NestedStructs[0].Fields.Select(f => f.Name).ToArray(), Is.EqualTo(new[] { "hp", "mp" }));
            }
            finally
            {
                RilsBehaviourSourceScanner.ClearScanCache();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }
    }
}
