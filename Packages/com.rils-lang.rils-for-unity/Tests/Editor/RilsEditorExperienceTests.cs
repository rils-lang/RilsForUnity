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
    }
}
